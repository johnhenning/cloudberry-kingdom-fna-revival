using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CloudberryKingdom.Online;
using CoreEngine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CloudberryKingdom
{
    internal sealed class OnlineMatch
    {
        private static readonly TimeSpan InitialFrameTimeout = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(2);
        private static OnlineMatch current;
        internal static OnlineLobbyMenu Configuring;
        internal static bool IsPlaying => current != null;
        internal static bool HasBufferedFrames => current?.buffered.Count > 0;
        internal const int StepsPerDraw = 3;

        private readonly LobbyClient client;
        private readonly HttpClient http;
        private readonly LobbyMembership membership;
        private readonly GameData parent;
        private readonly Action<string> onReturn;
        private readonly PlayerData[] localPlayers;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Queue<MatchFrame> buffered = new Queue<MatchFrame>();
        private Task<MatchFrame[]> exchange;
        private int activeSlots;
        private bool solo;
        private int tick;
        private bool enteredGame;

        private OnlineMatch(LobbyClient client, HttpClient http, LobbyMembership membership, GameData parent, Action<string> onReturn)
        {
            this.client = client;
            this.http = http;
            this.membership = membership;
            this.parent = parent;
            this.onReturn = onReturn;
            localPlayers = PlayerManager.Players;
        }

        internal static void Launch(LobbyClient client, HttpClient http, LobbyMembership membership, GameData parent, Action<string> onReturn)
        {
            var match = new OnlineMatch(client, http, membership, parent, onReturn);
            current = match;
            try
            {
                var players = new PlayerData[match.localPlayers.Length];
                for (int slot = 0; slot < players.Length; slot++)
                {
                    var member = Array.Find(membership.Lobby.Players, candidate => candidate.Slot == slot);
                    var player = new PlayerData();
                    player.Init(slot);
                    player.Exists = member != null;
                    if (player.Exists)
                        match.activeSlots |= 1 << slot;
                    player.StoredName = member?.Name ?? "";
                    players[slot] = player;
                }
                PlayerManager.Players = players;
                CoreGamepad.Clear();
                CoreGamepad.Update_EndOfStep();
                var setup = membership.Lobby.Match;
                if (membership.Lobby.Mode == CoopMode.Story)
                    CampaignSequence.Instance.StartAtLevel(setup.StoryLevel);
                else
                    CustomLevel_GUI.StartOnlineLevel(parent, setup);
            }
            catch (Exception error)
            {
                Tools.Log(error.ToString());
                match.End("Could not load the online game.");
            }
        }

        internal static bool AllowStep()
        {
            var match = current;
            if (match == null)
                return true;

            if (Tools.CurGameData == match.parent)
            {
                if (match.enteredGame)
                    match.End(null);
                return true;
            }

            match.enteredGame = true;
            if (Tools.CurGameData is StringWorldGameData world)
            {
                world.BackgroundPhsx();
                return false;
            }
            if (Tools.CurGameData.Loading || Tools.ShowLoadingScreen ||
                Tools.WorldMap is StringWorldGameData { WaitingForOnlineLevel: true })
                return false;

            return match.ApplyFrame();
        }

        private bool ApplyFrame()
        {
            var local = CloudberryKingdomGame.WindowInFocus ? SampleInput() : default;
            if (solo)
                return ApplySoloInput(local);

            if (buffered.Count == 0)
            {
                exchange ??= WaitForFrames(new FrameExchange(tick, local));
                if (!exchange.IsCompleted)
                    return false;
                try
                {
                    foreach (var frame in exchange.GetAwaiter().GetResult())
                        buffered.Enqueue(frame);
                    exchange = null;
                }
                catch (Exception error) when (error is LobbyServiceException or HttpRequestException
                    or OperationCanceledException or System.Text.Json.JsonException)
                {
                    Tools.Log(error.ToString());
                    ContinueSolo();
                    return ApplySoloInput(local);
                }
            }

            var next = buffered.Dequeue();
            tick++;
            if (buffered.Count == 0)
                exchange = WaitForFrames(new FrameExchange(tick, local));
            var disconnected = UpdateRoster(next.ActiveSlots);
            if (disconnected != null)
                ShowNotice(disconnected);
            ClearNativeInput();
            foreach (var player in membership.Lobby.Players)
                if ((activeSlots & (1 << player.Slot)) != 0)
                    CoreGamepad.SetOnlineState(player.Slot, ToGamePad(next.Inputs[player.Slot]));
            return true;
        }

        private string UpdateRoster(int nextSlots)
        {
            var removed = activeSlots & ~nextSlots;
            activeSlots = nextSlots;
            if (removed == 0)
                return null;

            string notice = null;
            foreach (var player in membership.Lobby.Players)
            {
                if ((removed & (1 << player.Slot)) == 0)
                    continue;
                if (Tools.CurGameData is ActionGameData)
                    PlayerManager.Get(player.Slot).Exists = PlayerManager.Get(player.Slot).IsAlive = false;
                else
                    Tools.CurGameData.RemovePlayer(player.Slot);
                notice = notice == null ? player.Name + " disconnected" : "Players disconnected";
            }
            return notice;
        }

        private void ContinueSolo()
        {
            solo = true;
            CloseConnection();
            UpdateRoster(1 << membership.Slot);
            ShowNotice("Connection lost. Continuing solo.");
        }

        private bool ApplySoloInput(MatchInput local)
        {
            ClearNativeInput();
            CoreGamepad.SetOnlineState(membership.Slot, ToGamePad(local));
            return true;
        }

        private static void ClearNativeInput()
        {
            Tools.Keyboard = Tools.PrevKeyboard = new KeyboardState();
            Tools.Mouse = Tools.PrevMouse = new MouseState();
            ButtonCheck.MouseInUse = false;
            CoreGamepad.Clear();
        }

        private static void ShowNotice(string message)
        {
            var game = Tools.CurGameData;
            var text = new GUI_Text(message, new Vector2(0, 715), true, Resources.LilFont)
            {
                FixedToCamera = true,
                PauseOnPause = false
            };
            game.AddGameObject(text);
            game.WaitThenDo(180, text.Release);
        }

        private async Task<MatchFrame[]> WaitForFrames(FrameExchange frame)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(frame.Tick == 0 ? InitialFrameTimeout : FrameTimeout);
            while (true)
            {
                try
                {
                    var result = await client.ExchangeAsync(membership, frame, timeout.Token).ConfigureAwait(false);
                    if (result.Frames.Length > 0)
                        return result.Frames;
                    await Task.Delay(5, timeout.Token).ConfigureAwait(false);
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(75, timeout.Token).ConfigureAwait(false);
                }
            }
        }

        private static readonly Buttons[] NetworkButtons =
        {
            Buttons.A, Buttons.B, Buttons.X, Buttons.Y, Buttons.Start,
            Buttons.LeftStick, Buttons.RightStick, Buttons.Back
        };

        private static MatchInput SampleInput()
        {
            GamePadState pad = default;
            for (int slot = 0; slot < 4 && !pad.IsConnected; slot++)
                pad = GamePad.GetState((PlayerIndex)slot);

            Vector2 direction = pad.ThumbSticks.Left;
            if (pad.IsButtonDown(Buttons.DPadLeft)) direction.X = -1;
            if (pad.IsButtonDown(Buttons.DPadRight)) direction.X = 1;
            if (pad.IsButtonDown(Buttons.DPadDown)) direction.Y = -1;
            if (pad.IsButtonDown(Buttons.DPadUp)) direction.Y = 1;
            var keyboard = Keyboard.GetState();
            if (keyboard.IsKeyDown(Keys.Left) || keyboard.IsKeyDown(ButtonCheck.Left_Secondary)) direction.X = -1;
            if (keyboard.IsKeyDown(Keys.Right) || keyboard.IsKeyDown(ButtonCheck.Right_Secondary)) direction.X = 1;
            if (keyboard.IsKeyDown(Keys.Down) || keyboard.IsKeyDown(ButtonCheck.Down_Secondary)) direction.Y = -1;
            bool jump = keyboard.IsKeyDown(Keys.Up) || keyboard.IsKeyDown(ButtonCheck.Up_Secondary);
            if (jump) direction.Y = 1;
            byte buttons = 0;
            for (int index = 0; index < NetworkButtons.Length; index++)
                if (pad.IsButtonDown(NetworkButtons[index]))
                    buttons |= (byte)(1 << index);
            if (jump || keyboard.IsKeyDown(Keys.Space) || keyboard.IsKeyDown(ButtonCheck.Go_Secondary)) buttons |= 1;
            if (keyboard.IsKeyDown(ButtonCheck.Back_Secondary)) buttons |= 2;
            if (keyboard.IsKeyDown(Keys.Escape) || keyboard.IsKeyDown(ButtonCheck.Start_Secondary)) buttons |= 16;

            return new MatchInput(
                (short)(Math.Clamp(direction.X, -1, 1) * short.MaxValue),
                (short)(Math.Clamp(direction.Y, -1, 1) * short.MaxValue), buttons);
        }

        private static GamePadState ToGamePad(MatchInput input)
        {
            var buttons = new List<Buttons>();
            for (int index = 0; index < NetworkButtons.Length; index++)
                if ((input.Buttons & (1 << index)) != 0)
                    buttons.Add(NetworkButtons[index]);
            return new GamePadState(new Vector2(input.X, input.Y) / short.MaxValue, Vector2.Zero, 0, 0, buttons.ToArray());
        }

        private void End(string error)
        {
            if (!solo)
                CloseConnection();
            if (error != null && Tools.CurGameData != parent)
            {
                var game = Tools.CurGameData;
                while (game.ParentGame != null && game.ParentGame != parent)
                    game = game.ParentGame;
                game.EndGame?.Invoke(false);
            }
            current = null;
            PlayerManager.Players = localPlayers;
            CoreGamepad.Clear();
            CoreGamepad.Update_EndOfStep();
            onReturn(error);
        }

        private void CloseConnection()
        {
            lifetime.Cancel();
            lifetime.Dispose();
            _ = LeaveAsync();
        }

        private async Task LeaveAsync()
        {
            try { await client.LeaveAsync(membership, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is LobbyServiceException or HttpRequestException or OperationCanceledException) { }
            finally { http.Dispose(); }
        }

        internal static void ShowError(GameData parent, string message)
        {
            parent.WaitThenDo(0, () => parent.AddGameObject(new OnlineErrorMenu(message)));
        }

        private sealed class OnlineErrorMenu : CkBaseMenu
        {
            private readonly string message;
            internal OnlineErrorMenu(string message) : base(false)
            {
                this.message = message;
                Constructor();
            }

            public override void Init()
            {
                base.Init();
                NoDelays();
                FontScale = .55f;
                MyPile = new DrawPile();
                MakeDarkBack();
                MyPile.Add(new Text(message, ItemFont, true, true) { Pos = new Vector2(0, 200) });
                MyMenu = new Menu { OnB = MenuReturnToCaller };
                NoBackIfNoCaller = false;
                AddItem(new MenuItem(new Text("Back", ItemFont, true)) { Go = ItemReturnToCaller });
            }

            public override void OnAdd()
            {
                base.OnAdd();
                Control = -2;
                SlideIn(0);
            }
        }
    }
}
