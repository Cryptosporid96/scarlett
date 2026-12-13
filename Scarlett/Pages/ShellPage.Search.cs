using Microsoft.UI.Xaml;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // The search bars' cursor, getting store games, and keeping the screens in step with downloads.
    public sealed partial class ShellPage
    {
        private static string StoreName(GameSource s) => UnifiedStore.StoreName(s);

        // ── Search bars (Library, Game Pass, Store) ─────────────────────
        // Moving onto a search bar only puts the cursor there; A starts typing and brings up the keyboard. Y does both.
        // Each screen keeps its own box (ISearchable); the bar is a region of the screen (ScreenRegions.Search), so the
        // cursor on it is the focus manager's.

        private bool SearchSelected => _focus.On(ScreenRegions.Search);

        private bool SearchEditing => ShowingTab is ISearchable search && search.SearchEditing;

        /// <summary>The cursor is on the current page's search bar (typing or not), so the page's own ring steps aside.</summary>
        private bool CursorOnSearch => (SearchSelected || SearchEditing) && ShowingTab is ISearchable;

        private void BeginSearch()
        {
            if (!SearchSelected) CursorTo(new FocusSpot(false, ScreenRegions.Search));
            (ShowingTab as ISearchable)?.BeginTyping();
            StartTyping();
            _searchKeyboardSeen = null;
            UpdateFooter();
            FooterOnceKeyboardSettles();
        }

        // ── The touch keyboard has the controller ──────────────────────
        // Windows' touch keyboard is typed on with the controller too (its Gamepad layout: the D-pad or left stick moves
        // between keys, A presses one, X is backspace, Y space and Menu Enter), and it never takes the focus from
        // Scarlett, so every press can also reach the search bar, where B (Done) and Up / Down leave the box and close
        // the keyboard. While the keyboard is up the bar leaves the controller to it, except B, which is Done; while it
        // is closed and the box still typed in, A brings it back. The other
        // ways the keyboard could go while typing are guarded in ShellPage.SearchTyping.cs.

        /// <summary>What the last look said about the keyboard during this typing, so a change is logged once.</summary>
        private bool? _searchKeyboardSeen;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchFooterTimer;

        /// <summary>Whether the touch keyboard is up while the search box is typed in, logged when that changes.</summary>
        private bool SearchKeyboardUp()
        {
            bool up = OnScreenKeyboard.Up(out string how);
            if (_searchKeyboardSeen != up)
            {
                _searchKeyboardSeen = up;
                DebugLogger.Log($"[Search] touch keyboard {(up ? "up: the controller is the keyboard's but for B" : "not up")} ({how})");
            }
            return up;
        }

        /// <summary>
        /// The keyboard comes up a moment after Y (and docked, Scarlett looks again before opening it itself), so the
        /// footer is brought up to date once that is settled.
        /// </summary>
        private void FooterOnceKeyboardSettles()
        {
            if (_searchFooterTimer == null)
            {
                _searchFooterTimer = DispatcherQueue.CreateTimer();
                _searchFooterTimer.Interval = System.TimeSpan.FromMilliseconds(700);
                _searchFooterTimer.IsRepeating = false;
                _searchFooterTimer.Tick += (t, _) => { t.Stop(); if (SearchEditing) UpdateFooter(); };
            }
            _searchFooterTimer.Stop();
            _searchFooterTimer.Start();
        }

        /// <summary>Off the search bar by its moves: Down (and B) back to the games, Up on to the header.</summary>
        private void LeaveSearch(bool toHeader)
        {
            if (SearchEditing)
            {
                EndTyping(toHeader ? "left for the header" : "left for the games");
                OnScreenKeyboard.Hide();
                // The page itself takes focus back (Root is a plain Grid and can't, which left the box focused).
                Focus(FocusState.Programmatic);
            }
            var to = _focus.Find(new FocusSpot(false, ScreenRegions.Search), toHeader ? FocusManager.Up : FocusManager.Down) ?? _focus.Start;
            if (to is { } spot) CursorTo(spot);
        }

        private void SelectCatalogContent()
        {
            if (CursorOnSearch) { LeaveSearch(false); return; }
            // Keep arrow keys on the page's controller path after a pointer selection inside a ScrollViewer.
            Focus(FocusState.Programmatic);
            if (!InContent && _focus.Start is { } start) CursorTo(start);
        }

        /// <summary>Lets go of the search box's typing when switching pages; showing the page puts the cursor where it starts.</summary>
        private void ResetSearchCursor()
        {
            if (SearchEditing) { EndTyping("page switched"); OnScreenKeyboard.Hide(); Focus(FocusState.Programmatic); }
        }

        private bool CatalogSearchInput(PadButton button)
        {
            if (!CursorOnSearch) return false;
            if (SearchEditing)
            {
                bool keyboardUp = SearchKeyboardUp();
                if (keyboardUp && OnScreenKeyboard.Assumed)
                {
                    // A keyboard opened with the toggle is seen by nothing, but while it is up it has the controller:
                    // Scarlett got no press at all while one was typed on (Go 2 docked, 2026-12-12). A press here means
                    // it went, most often by its own B, unseen. A brings it back, as on a bar with no keyboard; anything
                    // else does what it does with the keyboard closed.
                    OnScreenKeyboard.Forget($"{button} reached Scarlett");
                    keyboardUp = SearchKeyboardUp();
                    if (!keyboardUp && button == PadButton.A)
                    {
                        OnScreenKeyboard.Show();
                        _searchKeyboardSeen = null;
                        FooterOnceKeyboardSettles();
                        UpdateFooter();
                        return true;
                    }
                    UpdateFooter();
                }
                if (keyboardUp)
                {
                    // The bumpers switch pages as ever (which ends the typing and closes the keyboard): with a keyboard
                    // Scarlett only assumes is up, they and B are the way out.
                    if (button is PadButton.LB or PadButton.RB) return false;
                    if (button == PadButton.B)
                    {
                        (ShowingTab as ISearchable)?.SubmitSearch();
                        LeaveSearch(false);
                    }
                    else
                    {
                        TypingPress(button);
                        UpdateFooter(); // the keyboard may have been closed with its own button meanwhile
                    }
                    return true;
                }
                if (button is PadButton.LB or PadButton.RB) return false;
                // Still typing with the keyboard gone (closed by its own B, or by Windows): A brings it back, as it does
                // on the bar before typing (Go 2, 2026-12-12: A here used to finish the search and leave, so B then A
                // never brought the keyboard back). B is Done; Up and Down leave as ever.
                if (button == PadButton.A)
                {
                    DebugLogger.Log("[Search] A with the keyboard closed: bringing it back");
                    OnScreenKeyboard.Show();
                    _searchKeyboardSeen = null;
                    FooterOnceKeyboardSettles();
                    UpdateFooter();
                    return true;
                }
                if (button is PadButton.B or PadButton.Down or PadButton.Up)
                    DebugLogger.Log($"[Search] {button} with the keyboard closed: leaving the box");
                if (button == PadButton.B && ShowingTab is ISearchable search) search.SubmitSearch();
                if (button is PadButton.B or PadButton.Down) LeaveSearch(false);
                else if (button == PadButton.Up) LeaveSearch(true);
                return true;
            }
            switch (button)
            {
                case PadButton.A or PadButton.Y: BeginSearch(); return true;
                case PadButton.B or PadButton.Down: LeaveSearch(false); return true;
                case PadButton.Up: LeaveSearch(true); return true;
                case PadButton.Left or PadButton.Right: return true;
                default: return false; // bumpers, X, Menu and View work as usual
            }
        }

        /// <summary>Play it if installed, show its download if one is running, otherwise download it in Scarlett.</summary>
        private async Task GetStoreItemAsync(StoreItem s)
        {
            if (GameOptionsPanels.InstalledFor(s) is Game installed) { _gamePage.OpenGame(installed); return; }
            if (DownloadManager.Find(s) is DownloadJob job && job.Active) { _gameOptions.OpenOptions(); return; }
            // A theme preview signs in to nothing and downloads nothing (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (s.Source == GameSource.Epic)
            {
                try { _signIn.EpicSignedIn = await Legendary.IsSignedInAsync(); }
                catch { _signIn.EpicSignedIn = false; }
                if (!_signIn.EpicSignedIn)
                {
                    _signIn.OpenEpicSignIn(() => StartStoreDownload(s));
                    return;
                }
            }
            StartStoreDownload(s);
        }

        private void StartStoreDownload(StoreItem s)
        {
            if (DownloadManager.Find(s) is { Active: true }) return;
            UiSound.Play(ElementSoundKind.Invoke);
            DownloadManager.Start(s);
            ShowToast(L10n.Format("Downloading0", s.Title));
        }

        /// <summary>Library → Downloads, from the header's download indicator.</summary>
        private void ShowDownloads()
        {
            _librarySurface.ShowNext(LibraryViewModel.Downloads);
            ShowTab(_librarySurface);
        }

        /// <summary>Keep tile badges, the Downloads section and the header indicator in sync with downloads.</summary>
        private void OnDownloadsChanged()
        {
            _gamePassFeed.RefreshBadges();
            _storeFeed.RefreshPrices();
            if (_gamePage.Product != null) _gamePage.Refresh();
            _librarySurface.DownloadsChanged();

            var active = DownloadManager.ActiveJobs.ToList();
            bool wasShowing = DownloadIndicator.Visibility == Visibility.Visible;
            DownloadIndicator.Visibility = active.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (wasShowing != active.Count > 0) KeepHeaderPlace(wasShowing);
            if (active.Count > 0)
                DownloadIndicatorText.Text = active.Count == 1 ? active[0].Badge : $"{active.Count} · {active.Average(j => j.Progress):P0}";
        }
    }
}
