using System;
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
        private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(20);
        private static OnlineMatch current;
        internal static OnlineLobbyMenu Configuring;
        internal static bool IsPlaying => current != null;

        private readonly LobbyClient client;
        private readonly HttpClient http;
        private readonly LobbyMembership membership;
        private readonly GameData parent;
        private readonly Action<string> onReturn;
        private readonly PlayerData[] localPlayers;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private Task<MatchInput[]> exchange;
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
            if (Tools.ShowLoadingScreen ||
                Tools.WorldMap is StringWorldGameData { WaitingForOnlineLevel: true })
                return false;

            return match.ApplyFrame();
        }

        private bool ApplyFrame()
        {
            var local = CloudberryKingdomGame.WindowInFocus ? SampleInput() : default;
            exchange ??= WaitForFrame(new FrameExchange(tick, local));
            if (!exchange.IsCompleted)
                return false;

            MatchInput[] inputs;
            try
            {
                inputs = exchange.GetAwaiter().GetResult();
            }
            catch (Exception error)
            {
                Tools.Log(error.ToString());
                End("The online session ended.");
                return false;
            }

            tick++;
            exchange = WaitForFrame(new FrameExchange(tick, local));
            Tools.Keyboard = Tools.PrevKeyboard = new KeyboardState();
            Tools.Mouse = Tools.PrevMouse = new MouseState();
            ButtonCheck.MouseInUse = false;
            CoreGamepad.Clear();
            foreach (var player in membership.Lobby.Players)
                CoreGamepad.SetOnlineState(player.Slot, ToGamePad(inputs[player.Slot]));
            return true;
        }

        private async Task<MatchInput[]> WaitForFrame(FrameExchange frame)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(FrameTimeout);
            while (true)
            {
                var result = await client.ExchangeAsync(membership, frame, timeout.Token).ConfigureAwait(false);
                if (result.Inputs != null)
                    return result.Inputs;
                await Task.Delay(5, timeout.Token).ConfigureAwait(false);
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
            var keyboard = Tools.Keyboard;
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
            var buttons = new System.Collections.Generic.List<Buttons>();
            for (int index = 0; index < NetworkButtons.Length; index++)
                if ((input.Buttons & (1 << index)) != 0)
                    buttons.Add(NetworkButtons[index]);
            return new GamePadState(new Vector2(input.X, input.Y) / short.MaxValue, Vector2.Zero, 0, 0, buttons.ToArray());
        }

        private void End(string error)
        {
            lifetime.Cancel();
            lifetime.Dispose();
            _ = LeaveAsync();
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
