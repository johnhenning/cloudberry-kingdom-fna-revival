using CloudberryKingdom;
using Microsoft.Xna.Framework;
using System.Reflection;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
var mode = args[0];
int slot = int.Parse(args[1]);
bool host = slot == 0;
int seats = int.Parse(args[3]);
string profile = args[4];
bool publicRoom = args[5] == "public";
bool cutting = profile is "cut" or "host-cut" or "server-cut";
int last = cutting ? int.MaxValue : 460;
string Username(int index) => index == 0 ? "Lan-Host" : $"Guest-{index}";
long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
string coord = args[2];
Environment.SetEnvironmentVariable("CLOUDBERRY_LOBBY_NAME", "configured");
CloudberryKingdomGame.ProcessArgs(new[] { "--safe-window" });
CloudberryKingdomGame.StartAsFreeplay = true;
using var game = new XnaGameClass();
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
void Frames(int count)
{
    for (int i = 0; i < count; i++) game.RunOneFrame();
}
void WaitFor(Func<bool> predicate, string message, int seconds = 65)
{
    var end = DateTime.UtcNow.AddSeconds(seconds);
    while (!predicate() && DateTime.UtcNow < end) Frames(1);
    Check(predicate(), message);
}
void Choose(CkBaseMenu panel, string caption)
{
    var item = panel.MyMenu.Items.Single(item => item.MyText.FirstString() == caption);
    item.Go(item);
    Frames(3);
}
WaitFor(() => Tools.TitleGame is TitleGameData_Clouds, "title startup");
var title = (TitleGameData_Clouds)Tools.TitleGame;
Frames(24);
title.PressStart?.Hide();
if (title.PressStart != null) title.PressStart.Active = false;
CloudberryKingdomGame.PastPressStart = true;
typeof(Game).GetProperty("IsActive")!.SetValue(game, true);
var parent = new StartMenu_Clouds(title);
title.AddGameObject(parent);
parent.SlideIn(0);
Frames(3);
Check(parent.MyMenu.FindItemByName("OnlineCoop") == null, "standalone entry remains");
var option = parent.MyMenu.FindItemByName(mode == "story" ? "Campaign" : "Freeplay");
option.Go(option);
Frames(8);
var lobby = title.MyGameObjects.OfType<CkBaseMenu>().Single(x => x.GetType().Name == "OnlineLobbyMenu");
Check(!lobby.Hid && lobby.Active, "mode page invisible");
Choose(lobby, "Online Co-op");
Choose(lobby, "Change Username");
var entry = title.MyGameObjects.OfType<GUI_TextBox>().Single();
entry.Text = Username(slot);
entry.Enter();
Frames(4);
bool HasLabel(string caption) => lobby.MyPile.MyTextList.Any(t => t.Show && t.FirstString() == caption);
Check(HasLabel("Username  " + Username(slot)), "username setup failed");
if (host)
{
    Choose(lobby, "Host a Lobby");
    Choose(lobby, publicRoom ? "Public Lobby" : "Private Lobby");
    WaitFor(() => lobby.MyPile.MyTextList.Any(t => t.Show && t.FirstString().StartsWith("Join code  ")), "room creation");
    var code = lobby.MyPile.MyTextList.Single(t => t.Show && t.FirstString().StartsWith("Join code  ")).FirstString().Split(' ')[^1];
    File.WriteAllText(coord, code);
}
else
{
    WaitFor(() => File.Exists(coord) && new FileInfo(coord).Length == 6, "host code");
    if (publicRoom)
    {
        Choose(lobby, "Browse Public Lobbies");
        WaitFor(() => lobby.MyMenu.Items.Any(item => item.MyText.FirstString().StartsWith(Username(0))), "host absent from public browser");
        var listing = lobby.MyMenu.Items.Single(item => item.MyText.FirstString().StartsWith(Username(0)));
        listing.Go(listing);
    }
    else
    {
        Choose(lobby, "Join by Code");
        entry = title.MyGameObjects.OfType<GUI_TextBox>().Single();
        entry.Text = File.ReadAllText(coord);
        entry.Enter();
    }
    WaitFor(() => HasLabel(Username(slot)), "join");
    File.WriteAllText(coord + ".joined." + slot, "ok");
}
WaitFor(() => Enumerable.Range(0, seats).All(index => HasLabel(Username(index))), "roster missing usernames");
Check(lobby.MyPile.MyTextList.Count(t => t.Show && t.FirstString() == "Open Slot") == 4 - seats, "open slots mismatch");
Choose(lobby, "Toggle Ready");
WaitFor(() => lobby.Hid || lobby.MyPile.MyTextList.Count(t => t.Show && t.FirstString().EndsWith("Ready")) == seats, "ready check");
Console.WriteLine($"NETLOBBY {mode} {slot} {seats} {args[5]}");

const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
var backend = typeof(Game).Assembly.GetType("Microsoft.Xna.Framework.SDL3_FNAPlatform", true)!;
unsafe
{
    var desc = new SDL3.SDL.SDL_VirtualJoystickDesc {
        version = (uint)sizeof(SDL3.SDL.SDL_VirtualJoystickDesc),
        type = (ushort)SDL3.SDL.SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD,
        vendor_id = 0x045e, product_id = 0x0b13, nbuttons = 15, naxes = 6,
        button_mask = (1u << 15) - 1, axis_mask = (1u << 6) - 1,
    };
    uint id = SDL3.SDL.SDL_AttachVirtualJoystick(ref desc);
    Check(id != 0, SDL3.SDL.SDL_GetError());
    SDL3.SDL.SDL_FlushEvent((uint)SDL3.SDL.SDL_EventType.SDL_EVENT_GAMEPAD_ADDED);
    backend.GetMethod("INTERNAL_AddInstance", Static)!.Invoke(null, new object[] { id });
    var joystick = SDL3.SDL.SDL_OpenJoystick(id);
    if (host)
    {
        Choose(lobby, mode == "story" ? "Choose Chapter" : "Set Up Level");
        if (mode == "story")
        {
            var setup = title.MyGameObjects.OfType<StartMenu_Clouds_Campaign>().Single();
            typeof(StartMenu_Clouds_Campaign).GetMethod("Go", Instance, null, new[] { typeof(int) }, null)!.Invoke(setup, new object[] { 1 });
        }
        else
        {
            var setup = title.MyGameObjects.OfType<StartMenu_Clouds_CustomLevel>().Single();
            setup.StartLevelFromMenuData();
        }
    }
    var onlineMatch = typeof(XnaGameClass).Assembly.GetType("CloudberryKingdom.OnlineMatch", true)!;
    var current = onlineMatch.GetField("current", Static)!;
    var tickField = onlineMatch.GetField("tick", Instance)!;
    var soloField = onlineMatch.GetField("solo", Instance)!;
    var activeSlotsField = onlineMatch.GetField("activeSlots", Instance)!;
    bool IsSolo() => current.GetValue(null) is { } session && (bool)soloField.GetValue(session)!;
    int ActiveSlots() => current.GetValue(null) is { } session ? (int)activeSlotsField.GetValue(session)! : 0;
    int Tick() => current.GetValue(null) is { } session ? (int)tickField.GetValue(session)! : -1;
    WaitFor(() => Tick() >= 0, "online simulation never started");
    using var process = System.Diagnostics.Process.GetCurrentProcess();
    var initialCpu = process.TotalProcessorTime;
    var initialTime = Now();
    var streamField = onlineMatch.GetField("stream", Instance)!;
    var comparisons = new List<string>();
    var telemetry = new List<string> { $"clock {System.Diagnostics.Stopwatch.Frequency}" };
    var lastApplied = new bool[seats];
    int lastTick = -1;
    int continuedAt = -1;
    bool injected = false;
    var deadline = DateTime.UtcNow.AddSeconds(62);
    while (DateTime.UtcNow < deadline && Tick() < last)
    {
        int tick = Tick();
        if (tick < 0)
            break;
        if (cutting && ActiveSlots() == (1 << slot) && Tools.CurLevel.Bobs.Count == 1)
        {
            if (continuedAt < 0)
            {
                continuedAt = Tools.PhsxCount;
                Console.WriteLine($"NETCONTINUE {slot} tick {tick} solo {IsSolo()} at {Now()}");
            }
            if (Tools.PhsxCount - continuedAt >= 90)
                break;
        }
        if (tick != lastTick)
        {
            long at = Now();
            lastTick = tick;
            telemetry.Add($"tick {tick} {at}");
            if (tick > 0)
            {
                for (int player = 0; player < seats; player++)
                {
                    bool down = CoreEngine.CoreGamepad.IsPressed(player, CoreEngine.ControllerButtons.A);
                    if (down && !lastApplied[player])
                        telemetry.Add($"applied {player} {tick} {at}");
                    lastApplied[player] = down;
                }
            }
            short axis = (tick % 120 < 95) ? (short)(25000 - slot * 2500) : (short)0;
            SDL3.SDL.SDL_SetJoystickVirtualAxis(joystick, 0, axis);
            int start = 15 + slot * 9;
            bool jump = tick % 80 >= start && tick % 80 < start + 8;
            SDL3.SDL.SDL_SetJoystickVirtualButton(joystick, 0, jump);
            SDL3.SDL.SDL_UpdateJoysticks();
            if (tick % 80 == start)
                telemetry.Add($"pressed {slot} {tick} {Now()}");

            if (tick > 0 && Tools.CurLevel != null && Tools.CurLevel.Bobs.Count == seats)
            {
                var actors = string.Join(",", Tools.CurLevel.Bobs.OrderBy(b => b.MyPlayerIndex)
                    .Select(b => FormattableString.Invariant($"{b.MyPlayerIndex}:{b.Core.Data.Position.X:R}:{b.Core.Data.Position.Y:R}")));
                comparisons.Add($"{tick} {Tools.CurGameData.GetType().Name} {Tools.CurLevel.MyLevelSeed?.Seed} step{Tools.CurLevel.CurPhsxStep} {actors}");
            }
            if (host && !injected && tick >= 220)
            {
                File.WriteAllText(coord + ".fault", "now");
                injected = true;
            }
        }
        Frames(1);
    }
    if (cutting)
    {
        Check(continuedAt >= 0 && Tools.PhsxCount - continuedAt >= 90, $"did not continue 90 steps after disconnect, at tick {Tick()}");
        bool expectSolo = profile is "server-cut" or "host-cut" || slot == 1;
        Check(IsSolo() == expectSolo, "client unexpectedly remained on the network or went solo");
        Check(Tools.CurGameData is NormalGameData && Tools.CurLevel.Bobs.Count == 1, "did not remain in the level");
        Check(CoreEngine.CoreGamepad.IsConnected(slot), "survivor controlling wrong gamepad slot");
        Console.WriteLine($"NETCOMPLETE {mode} {slot} continued {Tools.PhsxCount - continuedAt} steps");
    }
    else
    {
        Check(Tick() >= last, $"simulation stopped at {Tick()}, {Tools.CurGameData.GetType().Name}");
        Check(comparisons.Count > 10, "players never spawned");
        Check(comparisons.DistinctBy(line => line.Split(' ')[^1]).Count() > 4, "player movement missing");
        Console.WriteLine($"NETCOMPLETE {mode} {slot} {Tick()}");
    }
    var stream = current.GetValue(null) is { } active
        ? streamField.GetValue(active) as CloudberryKingdom.Online.MatchStream : null;
    var seconds = (Now() - initialTime) / (double)System.Diagnostics.Stopwatch.Frequency;
    var cpu = (process.TotalProcessorTime - initialCpu).TotalSeconds / seconds;
    Console.WriteLine(FormattableString.Invariant(
        $"NETCOST {slot} {cpu:F3} {(stream?.SentBytes ?? 0) / seconds:F1} {(stream?.ReceivedBytes ?? 0) / seconds:F1}"));
    File.WriteAllLines(coord + "." + slot + ".states", comparisons);
    File.WriteAllLines(coord + "." + slot + ".time", telemetry);
    Thread.Sleep(1000);
}
