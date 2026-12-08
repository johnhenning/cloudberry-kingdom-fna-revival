using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CloudberryKingdom.Online;
using Microsoft.Xna.Framework;

namespace CloudberryKingdom
{
    internal sealed class OnlineLobbyMenu : CkBaseMenu
    {
        private enum Page { Mode, Home, Name, Host, Browse, Code, Room }

        private const int PageSize = 4;
        private const string InvalidAddress = "Use the host IP or an address like 192.168.1.50:5050.";
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        private LobbyClient client;
        private LobbyMembership membership;
        private LobbyListing[] listings = Array.Empty<LobbyListing>();
        private Page page;
        private int listingOffset;
        private bool redraw;
        private Text title;
        private Text status;
        private Text code;
        private Text codeHelp;
        private readonly Text[] roster = new Text[4];
        private readonly Text[] seatStatus = new Text[4];
        private QuadClass seatPanels;
        private readonly CoopMode mode;
        private readonly Action localPlay;
        private readonly Func<CkBaseMenu> makeSetupMenu;
        private static string playerName = LoadName();
        private CkBaseMenu setupMenu;
        private Task<LobbyState> starting;
        private bool transferred;
        private string ModeName => mode == CoopMode.Story ? "Story" : "Free Play";

        public OnlineLobbyMenu(CoopMode mode, Action localPlay, Func<CkBaseMenu> makeSetupMenu) : base(false)
        {
            this.mode = mode;
            this.localPlay = localPlay;
            this.makeSetupMenu = makeSetupMenu;
            Constructor();
        }
        private GUI_TextBox codeEntry;
        private Task pending;
        private Action complete;
        private DateTimeOffset nextRefresh;

        private static string NameFile => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CloudberryKingdom", "online-name.txt");

        private static string LoadName()
        {
            var configured = Environment.GetEnvironmentVariable("CLOUDBERRY_LOBBY_NAME")?.Trim();
            if (LobbyName.IsValid(configured))
                return configured;
            try
            {
                if (File.Exists(NameFile))
                {
                    var saved = File.ReadAllText(NameFile).Trim();
                    if (LobbyName.IsValid(saved))
                        return saved;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Tools.Log($"Could not read the online username: {error.Message}");
            }
            return null;
        }

        private void SaveName()
        {
            var name = codeEntry.Text.Trim();
            if (!LobbyName.IsValid(name))
            {
                SetStatus("Use 1 to 24 letters, digits, spaces, hyphens, or underscores.");
                codeEntry.GetFocus();
                return;
            }
            playerName = name;
            CloseCodeEntry();
            ShowPage(Page.Home);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(NameFile));
                File.WriteAllText(NameFile, name);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Tools.Log($"Could not save the online username: {error.Message}");
                SetStatus("Username set for this session.");
            }
        }

        public override void Init()
        {
            base.Init();
            NoDelays();
            FontScale = .55f;
            MyMenu = new Menu { OnB = menu => { Back(); return true; } };
            MyPile = new DrawPile();
            MakeDarkBack();
            title = AddText("Online Co-op", 565, .7f);
            code = AddText(null, 400, .55f);
            codeHelp = AddText(null, -375, .37f);
            seatPanels = new QuadClass("CharSelectPanels", 1778);
            seatPanels.Size = new Vector2(1778, 285);
            seatPanels.Pos = new Vector2(0, 55);
            seatPanels.Show = false;
            MyPile.Add(seatPanels);
            for (var slot = 0; slot < roster.Length; slot++)
            {
                float x = 880 * (slot - 1.5f);
                roster[slot] = AddText(null, 145, .42f);
                roster[slot].Pos = new Vector2(x, 145);
                seatStatus[slot] = AddText(null, -20, .34f);
                seatStatus[slot].Pos = new Vector2(x, -20);
            }
            status = AddText(null, -735, .36f);

            if (LobbyClient.TryParseAddress(Environment.GetEnvironmentVariable("CLOUDBERRY_LOBBY_URL"), out var uri))
            {
                http.BaseAddress = uri;
                client = new LobbyClient(http);
            }
            ShowPage(Page.Mode);
        }

        public override void OnAdd()
        {
            base.OnAdd();
            Control = -2; // Accept input from controllers before they join a local player slot.
            RenderPage();
            SlideIn(0);
            ButtonCheck.PreventInput();
        }

        private Text AddText(string value, float y, float scale)
        {
            // A blank label does not have a text run for SubstituteText to update.
            var text = new Text(value ?? "_", ItemFont, true, true)
            {
                Pos = new Vector2(0, y),
                Scale = scale,
                Show = value != null
            };
            MyPile.Add(text);
            return text;
        }

        private void AddChoice(string value, Action action) =>
            AddItem(new MenuItem(new Text(value, ItemFont, true)) { Go = item => action() });

        private void ShowPage(Page next)
        {
            page = next;
            redraw = true;
            SetStatus(client == null && next is not (Page.Mode or Page.Name) ? InvalidAddress : null);
        }

        private static void SetOptionalText(Text label, string value)
        {
            label.Show = !string.IsNullOrWhiteSpace(value);
            if (label.Show)
                label.SubstituteText(value);
        }

        private void RenderPage()
        {
            redraw = false;
            MyMenu.ClearList();
            MyMenu.CurIndex = 0;
            MyMenu.Active = true;
            ItemPos = new Vector2(0, 250);
            PosAdd = new Vector2(0, -115);
            SetOptionalText(code, null);
            SetOptionalText(codeHelp, null);
            seatPanels.Show = page == Page.Room;
            for (var slot = 0; slot < roster.Length; slot++)
            {
                SetOptionalText(roster[slot], null);
                SetOptionalText(seatStatus[slot], null);
            }

            switch (page)
            {
                case Page.Mode:
                    title.SubstituteText(ModeName);
                    AddChoice("Local Play", () =>
                    {
                        ReturnToCaller();
                        MyGame.WaitThenDo(1, localPlay);
                    });
                    AddChoice("Online Co-op", () => ShowPage(playerName == null ? Page.Name : Page.Home));
                    break;
                case Page.Name:
                    title.SubstituteText("Online Username");
                    SetOptionalText(code, "Choose the name other players will see");
                    SetOptionalText(codeHelp, "Type a name and press Enter. On controller, use D-pad and Start.");
                    OpenEntry(true);
                    break;
                case Page.Home:
                    title.SubstituteText($"{ModeName} Online Co-op");
                    SetOptionalText(code, $"Username  {playerName}");
                    AddChoice("Host a Lobby", () => ShowPage(Page.Host));
                    AddChoice("Join by Code", () => ShowPage(Page.Code));
                    AddChoice("Browse Public Lobbies", Browse);
                    AddChoice("Change Username", () => ShowPage(Page.Name));
                    break;
                case Page.Host:
                    title.SubstituteText("Host a Lobby");
                    AddChoice("Private Lobby", () => Host(LobbyVisibility.Private));
                    AddChoice("Public Lobby", () => Host(LobbyVisibility.Public));
                    break;
                case Page.Browse:
                    title.SubstituteText("Public Lobbies");
                    AddListings();
                    AddChoice("Refresh", Browse);
                    break;
                case Page.Code:
                    title.SubstituteText("Join by Code");
                    SetOptionalText(code, "Enter the six-character code");
                    SetOptionalText(codeHelp, "D-pad up/down changes a character. Confirm adds one. Start joins.");
                    OpenEntry(false);
                    break;
                case Page.Room:
                    title.SubstituteText($"{ModeName}  {membership.Lobby.Visibility} Lobby");
                    RenderRoom();
                    ItemPos = new Vector2(0, -290);
                    PosAdd = new Vector2(0, -100);
                    AddChoice("Toggle Ready", ToggleReady);
                    if (membership.IsHost)
                    {
                        AddChoice(mode == CoopMode.Story ? "Choose Chapter" : "Set Up Level", OpenSetup);
                        AddChoice("Copy Lobby Code", CopyLobbyCode);
                    }
                    break;
            }
            AddChoice(page == Page.Room ? "Leave Lobby" : "Back", Back);
            MyMenu.SelectItem(0);
        }

        private void AddListings()
        {
            if (listings.Length == 0)
                SetOptionalText(code, "No open public lobbies");
            var end = Math.Min(listingOffset + PageSize, listings.Length);
            for (var index = listingOffset; index < end; index++)
            {
                var listing = listings[index];
                AddChoice($"{listing.HostName}  {listing.PlayerCount}/{listing.Capacity}",
                    () => Run(token => client.JoinPublicAsync(playerName, listing.Id, token, mode), Joined, "Joining lobby..."));
            }

            if (listingOffset > 0)
                AddChoice("Previous Page", () => ChangeListingPage(-PageSize));
            if (end < listings.Length)
                AddChoice("Next Page", () => ChangeListingPage(PageSize));
        }

        private void ChangeListingPage(int delta)
        {
            listingOffset += delta;
            redraw = true;
        }

        private void Browse() => Run(token => client.BrowseAsync(token, mode), result =>
        {
            listings = result;
            listingOffset = 0;
            ShowPage(Page.Browse);
        }, "Loading public lobbies...");

        private void Host(LobbyVisibility visibility) =>
            Run(token => client.HostAsync(playerName, visibility, token, mode), Joined, "Creating lobby...");

        private void OpenEntry(bool editName)
        {
            MyMenu.Active = false;
            codeEntry = new GUI_TextBox(editName ? playerName ?? "_" : "_", Vector2.Zero, Vector2.One, .65f)
            {
                Control = Control,
                MaxLength = editName ? LobbyName.MaxLength : LobbyCode.Length,
                GamepadAlphabet = editName ? LobbyName.Alphabet : LobbyCode.Alphabet,
                FixedToCamera = false
            };
            codeEntry.Pos.SetCenter(Pos);
            codeEntry.Pos.RelVal = new Vector2(0, 115);
            if (editName)
                codeEntry.OnEnter += SaveName;
            else
                codeEntry.OnEnter += () => Run(
                    token => client.JoinByCodeAsync(playerName, codeEntry.Text.Trim('_'), token, mode),
                    Joined, "Joining lobby...");
            codeEntry.OnEscape += Back;
            MyGame.AddGameObject(codeEntry);
        }

        private void CloseCodeEntry()
        {
            if (codeEntry == null)
                return;
            codeEntry.Active = false;
            codeEntry.Release();
            codeEntry = null;
        }

        private void Joined(LobbyMembership result)
        {
            CloseCodeEntry();
            membership = result;
            nextRefresh = DateTimeOffset.UtcNow.AddSeconds(2);
            ShowPage(Page.Room);
        }

        private void RenderRoom()
        {
            SetOptionalText(code, membership.Lobby.JoinCode is { } joinCode
                ? $"Join code  {joinCode}"
                : "Waiting for the host to start");
            for (var slot = 0; slot < roster.Length; slot++)
            {
                var member = Array.Find(membership.Lobby.Players, player => player.Slot == slot);
                SetOptionalText(roster[slot], member?.Name ?? "Open Slot");
                roster[slot].Scale = .42f;
                var width = roster[slot].GetWorldWidth();
                if (width > 700)
                    roster[slot].Scale *= 700 / width;
                string role = slot == 0 ? "Host  " : "";
                if (slot == membership.Slot)
                    role += "You  ";
                SetOptionalText(seatStatus[slot], member == null ? null :
                    role + (member.Ready ? "Ready" : "Waiting"));
            }
        }

        private void OpenSetup()
        {
            var players = membership.Lobby.Players;
            if (players.Length < 2 || Array.Exists(players, player => !player.Ready))
            {
                SetStatus("At least two players must be ready.");
                return;
            }
            setupMenu = makeSetupMenu();
            OnlineMatch.Configuring = this;
            Hide();
            Call(setupMenu, 0);
        }

        public override void OnReturnTo()
        {
            if (OnlineMatch.Configuring == this)
                OnlineMatch.Configuring = null;
            setupMenu = null;
            base.OnReturnTo();
        }

        internal void StartMatch(MatchSetup setup)
        {
            if (starting == null)
                starting = client.StartAsync(membership, setup with { Protocol = MatchWire.Version }, lifetime.Token);
        }

        private void Launch(LobbyState state)
        {
            if (transferred)
                return;
            transferred = true;
            OnlineMatch.Configuring = null;
            Hide();
            setupMenu?.Hide();
            OnlineMatch.Launch(client, http, membership with { Lobby = state }, MyGame, ReturnFromMatch);
        }

        private void ReturnFromMatch(string error)
        {
            transferred = false;
            setupMenu?.Release();
            setupMenu = null;
            ReturnToCaller();
            if (error != null)
                OnlineMatch.ShowError(MyGame, error);
        }

        private void CopyLobbyCode()
        {
            var value = membership.Lobby.JoinCode;
            if (value != null)
                SetStatus(GUI_TextBox.TryCopyText(value) ? "Code copied" : "Clipboard unavailable");
        }

        private void UpdateRoom(LobbyState state)
        {
            membership = membership with { Lobby = state };
            if (state.Match != null)
                Launch(state);
            else
                RenderRoom();
        }

        private void ToggleReady()
        {
            var member = Array.Find(membership.Lobby.Players, player => player.Slot == membership.Slot);
            if (member != null)
                Run(token => client.SetReadyAsync(membership, !member.Ready, token), UpdateRoom, "Updating ready status...");
        }

        private void Back()
        {
            if (pending != null)
                return;
            if (page == Page.Mode)
                ReturnToCaller();
            else if (page == Page.Home || page == Page.Name)
            {
                CloseCodeEntry();
                ShowPage(page == Page.Name && playerName != null ? Page.Home : Page.Mode);
            }
            else if (page == Page.Room)
                Run(async token =>
                {
                    await client.LeaveAsync(membership, token);
                    return true;
                }, _ => ReturnHome(), "Leaving lobby...");
            else
                ReturnHome();
        }

        private void ReturnHome()
        {
            CloseCodeEntry();
            membership = null;
            ShowPage(Page.Home);
        }

        private void SetStatus(string message) =>
            SetOptionalText(status, message?.Replace("{", "(").Replace("}", ")"));

        private void Run<T>(Func<CancellationToken, Task<T>> start, Action<T> finish, string message)
        {
            if (pending != null)
                return;
            if (client == null)
            {
                SetStatus(InvalidAddress);
                codeEntry?.GetFocus();
                return;
            }
            if (message != null)
                SetStatus(message);

            var task = start(lifetime.Token);
            pending = task;
            complete = () =>
            {
                var result = task.GetAwaiter().GetResult();
                if (message != null)
                    SetStatus(null);
                finish(result);
            };
        }

        protected override void MyPhsxStep()
        {
            if (starting is { IsCompleted: true })
            {
                var start = starting;
                starting = null;
                try
                {
                    Launch(start.GetAwaiter().GetResult());
                }
                catch (Exception error)
                {
                    setupMenu?.ReturnToCaller();
                    SetStatus(error is LobbyServiceException ? error.Message : "Could not start the game.");
                }
            }

            if (pending is { IsCompleted: true })
            {
                pending = null;
                var finish = complete;
                complete = null;
                try
                {
                    finish();
                }
                catch (LobbyServiceException exception)
                {
                    if (page == Page.Room && exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                    {
                        setupMenu?.ReturnToCaller();
                        ReturnHome();
                    }
                    SetStatus(exception.Message);
                    codeEntry?.GetFocus();
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
                    or System.Text.Json.JsonException or NotSupportedException)
                {
                    SetStatus($"Could not reach {http.BaseAddress.GetLeftPart(UriPartial.Authority)}.");
                    codeEntry?.GetFocus();
                }
            }

            if (redraw)
                RenderPage();

            if ((Active || setupMenu != null) && !transferred && page == Page.Room && pending == null && DateTimeOffset.UtcNow >= nextRefresh)
            {
                nextRefresh = DateTimeOffset.UtcNow.AddSeconds(2);
                Run(token => client.RefreshAsync(membership, token), UpdateRoom, null);
            }
            base.MyPhsxStep();
        }

        protected override void ReleaseBody()
        {
            CloseCodeEntry();
            if (OnlineMatch.Configuring == this)
                OnlineMatch.Configuring = null;
            lifetime.Cancel();
            lifetime.Dispose();
            if (!transferred)
                http.Dispose();
            base.ReleaseBody();
        }
    }
}
