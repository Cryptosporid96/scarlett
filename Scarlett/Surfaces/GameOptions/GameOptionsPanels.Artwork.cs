using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    // A game's artwork: the art menu and pickers of ≡ Options, refreshing a game's art, and the one-time offer to fix Xbox
    // tile art.
    internal sealed partial class GameOptionsPanels
    {
        private void OpenArtMenu(Game g)
        {
            // Every page under it picks or resets the game's art: a theme preview opens none of them.
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var p = new PadPanel(PanelSide.Right, L10n.Get("ChangeArtwork"), g.Name);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("Cover"), Detail = L10n.Get("LibraryGridAndHomePortraitTiles"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Cover) },
                new PadRow { Label = L10n.Get("RectangleTile"), Detail = L10n.Get("WideAndExpandedTilesOnHome"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Landscape) },
                new PadRow { Label = L10n.Get("Banner"), Detail = L10n.Get("HomeBackground"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Hero) },
                new PadRow { Label = L10n.Get("Logo"), Detail = L10n.Get("TitleOnHome"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Logo) },
                new PadRow { Label = L10n.Get("SquareTile"), Detail = L10n.Get("HomeRowInSquareAndFixedSquare"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Square) },
                new PadRow { Label = L10n.Get("ResetAllToDefault"), Glyph = "\uE777", Invoke = () => { ArtworkService.Reset(g); _host.CloseAllPanels(); RefreshArt(g); } },
            });
            _host.OpenPanel(p);
        }

        private void OpenArtPicker(Game g, ArtKind kind)
        {
            var name = L10n.Get(kind switch { ArtKind.Cover => "Cover", ArtKind.Landscape => "RectangleTile", ArtKind.Hero => "Banner", ArtKind.Square => "SquareTile", _ => "Logo" });
            var grid = new CoverGrid { WidensWithScreen = true }; // a full-screen panel
            switch (kind)
            {
                case ArtKind.Cover: grid.SetAspectColumns(6, ArtworkService.CoverAspect); break;
                case ArtKind.Landscape: grid.SetAspectColumns(3, ArtworkService.LandscapeAspect); break;
                case ArtKind.Hero: grid.SetColumns(2, 500, 180); break;
                case ArtKind.Square: grid.SetAspectColumns(4, ArtworkService.TileAspect(kind)); break;
                default: grid.SetColumns(4, 240, 140); break;
            }
            var searchButton = new Button { Content = L10n.Get("SearchByGameName"), Margin = new Thickness(6, 0, 0, 8) };
            // Says when SteamGridDB wasn't part of the choices (no key, key turned down, no answer): otherwise the other
            // sources' art looks like everything there is.
            var sgdbNote = new TextBlock
            {
                FontSize = TypeRamp.BodySmall,
                Foreground = Palette.Paint(Palette.TextSecondary),
                TextWrapping = TextWrapping.WrapWholeWords,
                Margin = new Thickness(6, 0, 0, 8),
                Visibility = Visibility.Collapsed,
            };
            var head = new StackPanel();
            head.Children.Add(searchButton);
            head.Children.Add(sgdbNote);
            var p = new PadPanel(PanelSide.Full, L10n.Format("ChooseA", name), g.Name) { Extra = head };
            p.SetBody(grid);
            p.SetHints(("A", L10n.Get("UseThis")), ("Y", L10n.Get("Search")), ("B", L10n.Get("Back")));

            string? currentSearch = null;
            int searchRequest = 0;
            bool applying = false;
            void EditSearch()
            {
                if (!applying) OpenArtworkSearch(currentSearch ?? g.MatchName, query => _ = LoadChoicesAsync(query));
            }
            searchButton.Click += (_, _) => EditSearch();
            p.ExtraInput = b =>
            {
                if (b == PadButton.Y) { EditSearch(); return true; }
                return b != PadButton.B && grid.Handle(b);
            };
            grid.Activated += async item =>
            {
                if (applying || item.Tag is not ArtChoice choice) return;
                applying = true;
                _host.ShowToast(L10n.Format("Applying0", name), NoticeKind.Working);
                var file = await ArtworkService.SetChoiceAsync(g, kind, choice.Url);
                applying = false;
                if (file == null) { _host.ShowToast(L10n.Get("CouldnTDownloadThatImage"), NoticeKind.Error); return; }
                if (_host.TopPanel == p) _host.CloseAllPanels();
                RefreshArtworkViews();
                _host.ShowToast(L10n.Get("ArtworkUpdated"));
            };
            _host.OpenPanel(p);
            _ = LoadChoicesAsync(null);

            async Task LoadChoicesAsync(string? query)
            {
                int request = ++searchRequest;
                currentSearch = query;
                p.Title = query ?? g.Name;
                grid.SetItems(Array.Empty<CoverItem>(), L10n.Get("LookingForArtwork"));
                sgdbNote.Visibility = Visibility.Collapsed;
                try
                {
                    var (choices, sgdb) = await ArtworkService.GetChoicesAsync(g, kind, query);
                    if (request != searchRequest || !_host.IsPanelOpen(p)) return;
                    var note = sgdb switch
                    {
                        SgdbSearchState.NoKey => L10n.Get("ArtworkSgdbNoKey"),
                        SgdbSearchState.KeyRejected => L10n.Get("ArtworkSgdbKeyRejected"),
                        SgdbSearchState.Unreachable => L10n.Get("ArtworkSgdbUnreachable"),
                        _ => null,
                    };
                    sgdbNote.Text = note ?? "";
                    sgdbNote.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
                    var items = new List<CoverItem>();
                    foreach (var choice in choices)
                    {
                        var item = new CoverItem
                        {
                            Tag = choice,
                            Badge = choice.Label,
                            Artwork = () => ArtworkService.GetUrlAsync(choice.ThumbUrl, "thumb_" + choice.ThumbUrl.GetHashCode().ToString("X8")),
                            DecodeWidth = kind == ArtKind.Cover ? 300 : 600,
                            ArtStretch = kind == ArtKind.Landscape || choice.CropToFill ? Stretch.UniformToFill : Stretch.Uniform,
                        };
                        items.Add(item);
                    }
                    grid.SetItems(items, L10n.Get("NoArtworkFoundTryAnotherName"));
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Art] picker search failed: {ex.Message}");
                    if (request == searchRequest && _host.IsPanelOpen(p))
                        grid.SetItems(Array.Empty<CoverItem>(), "Couldn't load artwork. Search again to retry.");
                }
            }

        }

        private void OpenArtworkSearch(string current, Action<string?> search, string? title = null, string? subtitle = null)
        {
            var box = new TextBox { Text = current, PlaceholderText = L10n.Get("GameName"), MaxLength = 180, IsSpellCheckEnabled = false };
            var p = new PadPanel(PanelSide.Right, title ?? L10n.Get("ArtworkSearch"), subtitle ?? L10n.Get("SearchByGameName"), 440) { Extra = box };
            void Submit(string? query)
            {
                _host.ClosePanel();
                search(SettingsStore.Clean(query));
            }
            void TypeTitle()
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
                OnScreenKeyboard.Show();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                Submit(box.Text);
            };
            p.Closed += OnScreenKeyboard.Hide;
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("Search"), Glyph = "\uE721", Invoke = () => Submit(box.Text) },
                new PadRow { Label = L10n.Get("TypeATitle"), Glyph = "\uE765", Invoke = TypeTitle },
                new PadRow { Label = L10n.Get("UseOriginalGame"), Glyph = "\uE777", Invoke = () => Submit(null) },
            });
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
            box.DispatcherQueue.TryEnqueue(TypeTitle);
        }

        internal void OfferArtworkRefresh()
        {
            long probe = FrameProbe.Stamp();
            try { OfferArtworkRefreshCore(); }
            finally { FrameProbe.AddWorkSince("queued:artwork-offer", probe); }
        }

        private void OfferArtworkRefreshCore()
        {
            var settings = SettingsStore.Data;
            if (!settings.OnboardingCompleted || settings.XboxArtworkUpdateSeen || !_host.ShellVisible
                || _host.ShowingTab != _homeSurface || _host.TopPanel != null || _tour.TourActive || _gamePage.IsOpen || _host.GameMenuOpen || _gamePage.Viewer.IsOpen
                || _launch.GameStarting || !GameSession.IsForeground(App.MainHwnd))
                return;
            var xboxGames = LibraryService.Games.Where(game => game.Source == GameSource.Xbox).ToArray();
            if (xboxGames.Length == 0) return;

            var panel = new PadPanel(PanelSide.Full, L10n.Get("ArtworkUpdate"), L10n.Get("FixXboxTileArtwork"))
            {
                Extra = new TextBlock
                {
                    Text = L10n.Get("XboxArtworkThatUsedOldTile"),
                    FontSize = TypeRamp.Subtitle,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Thickness(16, 0, 16, 20),
                }
            };
            panel.Closed += () =>
            {
                settings.XboxArtworkUpdateSeen = true;
                SettingsStore.Save();
            };
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("FixXboxArtwork"), Glyph = "\uE72C", Invoke = async () =>
                    {
                        _host.ClosePanel();
                        _host.ShowToast(L10n.Get("LookingForXboxArtworkThatFits"), NoticeKind.Working);
                        try
                        {
                            int updated = await ArtworkService.RefreshXboxTileArtAsync(xboxGames);
                            if (updated > 0) RefreshArtworkViews();
                            _host.ShowToast(updated switch
                            {
                                0 => L10n.Get("XboxArtworkNoReplacement"),
                                1 => L10n.Get("XboxArtworkUpdatedSingle"),
                                _ => L10n.Format("XboxArtworkUpdatedCount", updated),
                            });
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[Art] artwork refresh failed: {ex.Message}");
                            _host.ShowToast(L10n.Get("CouldnTRefreshXboxArtwork"), NoticeKind.Error);
                        }
                    } },
                new PadRow { Label = L10n.Get("KeepCurrentArtwork"), Glyph = "\uE73E", Invoke = _host.ClosePanel },
            }, 1);
            panel.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("KeepCurrent")));
            _host.OpenPanel(panel);
        }

        private void RefreshArt(Game game)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            ArtworkService.Forget(game);
            RefreshArtworkViews();
            _host.ShowToast(L10n.Format("RefreshingArtworkFor0", game.Name));
        }

        private void RefreshArtworkViews()
        {
            _homeSurface.ForgetHeroArt();
            _homeSurface.RedrawQuickResume();
            _host.Rebuild();
            _gamePage.ReloadArt();
        }
    }
}
