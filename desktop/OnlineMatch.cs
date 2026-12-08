using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        internal static bool HasBufferedFrames => current is { } match &&
            (match.buffered.Count > 0 || (!match.solo && match.stream != null && match.membership.IsHost && match.accumulator >= StepSeconds));
        internal const int StepsPerDraw = 6;
        private const double StepSeconds = 1d / 60;

        private readonly LobbyClient client;
        private readonly HttpClient http;
        private readonly LobbyMembership membership;
        private readonly GameData parent;
        private readonly Action<string> onReturn;
        private readonly PlayerData[] localPlayers;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Queue<MatchFrame> buffered = new Queue<MatchFrame>();
        private Task<MatchFrame[]> exchange;
        private readonly MatchStream stream;
        private readonly MatchInput[] remoteInput = new MatchInput[MatchWire.Slots];
        private readonly long[] lastInput = new long[MatchWire.Slots];
        private long lastClock;
        private long matchStarted;
        private long lastPacket;
        private long lastSend;
        private int sequence;
        private int received;
        private int mismatches;
        private long nextDiagnostics;
        private long diagnosticsAt;
        private long diagnosticsSent;
        private long diagnosticsReceived;
        private GUI_Text diagnostics;
        private GameData diagnosticsGame;
        private static readonly bool ShowDiagnostics = Environment.GetEnvironmentVariable("CLOUDBERRY_NET_DEBUG") == "1";
        private double accumulator;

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
            if (membership.Lobby.Match?.Protocol == MatchWire.Version)
            {
                stream = new MatchStream(http.BaseAddress, membership, lifetime.Token);
                lastPacket = Stopwatch.GetTimestamp();
            }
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

            return match.stream != null && !match.solo ? match.ApplyStreamFrame() : match.ApplyFrame();
        }

        private bool ApplyStreamFrame()
        {
            var now = Stopwatch.GetTimestamp();
            var local = CloudberryKingdomGame.WindowInFocus ? SampleInput() : default;
            if (stream.Completion.IsCompleted)
            {
                if (stream.Completion.Exception is { } error)
                    Tools.Log(error.GetBaseException().ToString());
                ContinueSolo();
                return ApplySoloInput(local);
            }

            if (ShowDiagnostics && now >= nextDiagnostics)
                UpdateDiagnostics(now);

            int packets = 0;
            while (packets++ < MatchWire.History && stream.Receive(out var packet))
            {
                if (membership.IsHost && packet[0] == MatchWire.Input)
                {
                    var slot = MatchWire.Slot(packet);
                    if (slot > 0 && slot < MatchWire.Slots)
                    {
                        remoteInput[slot] = MatchWire.ReadInput(packet);
                        lastInput[slot] = now;
                    }
                }
                else if (!membership.IsHost && packet[0] == MatchWire.Frame &&
                    MatchWire.Sequence(packet) == received && buffered.Count < MatchWire.History)
                {
                    received++;
                    lastPacket = now;
                    buffered.Enqueue(MatchWire.ReadFrame(packet));
                }
                else
                {
                    ContinueSolo();
                    return ApplySoloInput(local);
                }
            }

            if (membership.IsHost)
            {
                if (lastClock == 0)
                {
                    matchStarted = now;
                    accumulator = StepSeconds;
                }
                else
                    accumulator = Math.Min(StepsPerDraw * StepSeconds,
                        accumulator + Stopwatch.GetElapsedTime(lastClock, now).TotalSeconds);
                lastClock = now;
                if (accumulator < StepSeconds)
                    return false;
                accumulator -= StepSeconds;

                var slots = activeSlots;
                var inputs = (MatchInput[])remoteInput.Clone();
                inputs[0] = local;
                for (int slot = 1; slot < MatchWire.Slots; slot++)
                {
                    var age = Stopwatch.GetElapsedTime(lastInput[slot] == 0 ? matchStarted : lastInput[slot], now).TotalSeconds;
                    if (age >= .25)
                        inputs[slot] = default;
                    if (age >= (lastInput[slot] == 0 ? 7 : 3))
                        slots &= ~(1 << slot);
                }
                var frame = new MatchFrame(inputs, slots, tick % 3 == 0 ? ComputeChecksum() : 0);
                if (!stream.Send(MatchWire.EncodeFrame(tick, frame)))
                {
                    ContinueSolo();
                    return ApplySoloInput(local);
                }
                ApplyInputs(frame);
                return true;
            }

            if (lastSend == 0 || Stopwatch.GetElapsedTime(lastSend, now).TotalSeconds >= StepSeconds)
            {
                lastSend = now;
                if (!stream.Send(MatchWire.EncodeInput(sequence++, local)))
                {
                    ContinueSolo();
                    return ApplySoloInput(local);
                }
            }
            if (buffered.TryDequeue(out var next))
            {
                if ((next.ActiveSlots & (1 << membership.Slot)) == 0)
                {
                    ContinueSolo();
                    return ApplySoloInput(local);
                }
                if (next.PreviousStateChecksum is { } checksum && checksum != 0 && checksum != ComputeChecksum())
                {
                    mismatches++;
                    if (mismatches == 1 || mismatches % 60 == 0)
                        Console.Error.WriteLine($"online_checksum_mismatch tick={tick} count={mismatches} slot={membership.Slot}");
                }
                ApplyInputs(next);
                return true;
            }
            if (Stopwatch.GetElapsedTime(lastPacket, now) >= TimeSpan.FromSeconds(8))
            {
                ContinueSolo();
                return ApplySoloInput(local);
            }
            return false;
        }

        private static uint ComputeChecksum()
        {
            var level = Tools.CurLevel;
            if (level == null || Tools.CurGameData is not NormalGameData)
                return 0;
            uint hash = 2166136261;
            void Add(int value) => hash = unchecked((hash ^ (uint)value) * 16777619);
            Add(level.CurPhsxStep);
            foreach (var bob in level.Bobs)
            {
                Add((int)bob.MyPlayerIndex);
                Add((int)MathF.Round(bob.Core.Data.Position.X * 10));
                Add((int)MathF.Round(bob.Core.Data.Position.Y * 10));
                Add((int)MathF.Round(bob.Core.Data.Velocity.X * 10));
                Add((int)MathF.Round(bob.Core.Data.Velocity.Y * 10));
                Add((bob.Dead ? 1 : 0) | (bob.Dying ? 2 : 0));
            }
            return hash | 1;
        }

        private void UpdateDiagnostics(long now)
        {
            nextDiagnostics = now + Stopwatch.Frequency / 4;
            var sent = stream.SentBytes;
            var receivedBytes = stream.ReceivedBytes;
            var interval = diagnosticsAt == 0 ? 1 : Stopwatch.GetElapsedTime(diagnosticsAt, now).TotalSeconds;
            var upload = (sent - diagnosticsSent) / interval;
            var download = (receivedBytes - diagnosticsReceived) / interval;
            diagnosticsAt = now;
            diagnosticsSent = sent;
            diagnosticsReceived = receivedBytes;
            var status = $"Online {(membership.IsHost ? "host" : "guest")}  Tick {tick}  " +
                $"Received {(membership.IsHost ? tick : received)}  Queue {buffered.Count}  Mismatches {mismatches}  " +
                $"Up {upload:F0} Down {download:F0} B/s";
            if (diagnosticsGame != Tools.CurGameData)
            {
                diagnosticsGame = Tools.CurGameData;
                diagnostics = new GUI_Text(status, new Vector2(0, 860), true, Resources.LilFont)
                {
                    FixedToCamera = true
                };
                diagnosticsGame.AddGameObject(diagnostics);
            }
            else
                diagnostics.MyText.SubstituteText(status);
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
            ApplyInputs(next);
            if (buffered.Count == 0)
                exchange = WaitForFrames(new FrameExchange(tick, local));
            return true;
        }

        private void ApplyInputs(MatchFrame next)
        {
            tick++;
            var disconnected = UpdateRoster(next.ActiveSlots);
            if (disconnected != null)
                ShowNotice(disconnected);
            ClearNativeInput();
            foreach (var player in membership.Lobby.Players)
                if ((activeSlots & (1 << player.Slot)) != 0)
                    CoreGamepad.SetOnlineState(player.Slot, ToGamePad(next.Inputs[player.Slot]));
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
            if (diagnosticsGame == Tools.CurGameData)
                diagnostics?.Release();
            buffered.Clear();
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
            if (diagnosticsGame == Tools.CurGameData)
                diagnostics?.Release();
            current = null;
            PlayerManager.Players = localPlayers;
            CoreGamepad.Clear();
            CoreGamepad.Update_EndOfStep();
            onReturn(error);
        }

        private void CloseConnection()
        {
            lifetime.Cancel();
            if (stream != null)
                _ = stream.Completion.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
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
