using System;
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
        private enum Page { Home, Host, Browse, Code, Room }

        private const int PageSize = 4;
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
        private GUI_TextBox codeEntry;
        private Task pending;
        private Action complete;
        private DateTimeOffset nextRefresh;

        private static string PlayerName
        {
            get
            {
                var name = Environment.GetEnvironmentVariable("CLOUDBERRY_LOBBY_NAME");
                return string.IsNullOrWhiteSpace(name) ? "Player" : name;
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
            for (var slot = 0; slot < roster.Length; slot++)
                roster[slot] = AddText(null, 255 - 110 * slot, .5f);
            status = AddText(null, -560, .38f);

            var address = Environment.GetEnvironmentVariable("CLOUDBERRY_LOBBY_URL") ?? "http://127.0.0.1:5050";
            if (Uri.TryCreate(address.TrimEnd('/') + "/", UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                http.BaseAddress = uri;
                client = new LobbyClient(http);
            }
            ShowPage(Page.Home);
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
            SetStatus(null);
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
            foreach (var row in roster)
                SetOptionalText(row, null);

            switch (page)
            {
                case Page.Home:
                    title.SubstituteText("Online Co-op");
                    AddChoice("Host a Lobby", () => ShowPage(Page.Host));
                    AddChoice("Join by Code", () => ShowPage(Page.Code));
                    AddChoice("Browse Public Lobbies", Browse);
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
                    OpenCodeEntry();
                    break;
                case Page.Room:
                    title.SubstituteText(membership.Lobby.Visibility == LobbyVisibility.Private
                        ? "Private Lobby" : "Public Lobby");
                    RenderRoom();
                    ItemPos = new Vector2(0, -210);
                    AddChoice("Toggle Ready", ToggleReady);
                    if (membership.IsHost)
                        AddChoice("Copy Lobby Code", CopyLobbyCode);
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
                    () => Run(token => client.JoinPublicAsync(PlayerName, listing.Id, token), Joined, "Joining lobby..."));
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

        private void Browse() => Run(token => client.BrowseAsync(token), result =>
        {
            listings = result;
            listingOffset = 0;
            ShowPage(Page.Browse);
        }, "Loading public lobbies...");

        private void Host(LobbyVisibility visibility) =>
            Run(token => client.HostAsync(PlayerName, visibility, token), Joined, "Creating lobby...");

        private void OpenCodeEntry()
        {
            MyMenu.Active = false;
            codeEntry = new GUI_TextBox("_", Vector2.Zero)
            {
                Control = Control,
                MaxLength = LobbyCode.Length,
                GamepadAlphabet = LobbyCode.Alphabet,
                FixedToCamera = false
            };
            codeEntry.Pos.SetCenter(Pos);
            codeEntry.Pos.RelVal = new Vector2(0, 115);
            codeEntry.OnEnter += () => Run(
                token => client.JoinByCodeAsync(PlayerName, codeEntry.Text.Trim('_'), token), Joined, "Joining lobby...");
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
            SetOptionalText(code, membership.Lobby.JoinCode is { } joinCode ? $"Join code  {joinCode}" : "Free Play lobby");
            foreach (var row in roster)
                SetOptionalText(row, null);
            foreach (var member in membership.Lobby.Players)
            {
                if (member.Slot < 0 || member.Slot >= roster.Length)
                    continue;
                string role = member.Slot == 0 ? "  Host" : "";
                string ready = member.Ready ? "  Ready" : "  Waiting";
                SetOptionalText(roster[member.Slot], $"{member.Slot + 1}  {member.Name}{role}{ready}");
            }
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
            if (page == Page.Home)
                ReturnToCaller();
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
                SetStatus("The lobby service address is invalid.");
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
                        ReturnHome();
                    SetStatus(exception.Message);
                    codeEntry?.GetFocus();
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
                    or System.Text.Json.JsonException or NotSupportedException)
                {
                    SetStatus("Could not reach the lobby service.");
                    codeEntry?.GetFocus();
                }
            }

            if (redraw)
                RenderPage();

            if (Active && page == Page.Room && pending == null && DateTimeOffset.UtcNow >= nextRefresh)
            {
                nextRefresh = DateTimeOffset.UtcNow.AddSeconds(2);
                Run(token => client.RefreshAsync(membership, token), UpdateRoom, null);
            }
            base.MyPhsxStep();
        }

        protected override void ReleaseBody()
        {
            CloseCodeEntry();
            lifetime.Cancel();
            lifetime.Dispose();
            http.Dispose();
            base.ReleaseBody();
        }
    }
}
