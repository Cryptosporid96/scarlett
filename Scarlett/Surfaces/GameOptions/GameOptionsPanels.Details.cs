using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    // A game's details on its page (≡ Options → Game details): the store game they come from, and a description of your own.
    internal sealed partial class GameOptionsPanels
    {
        private void OpenDetailsMenu(Game g)
        {
            // Every row of it picks, writes or resets the game's details: a theme preview opens none of them.
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var keys = new[] { g.Key };
            var p = new PadPanel(PanelSide.Right, L10n.Get("GameDetails"), g.Name);
            var rows = new List<PadRow>();
            if (g.Source != GameSource.Steam) // a Steam game always uses its own record
                rows.Add(new PadRow
                {
                    Label = L10n.Get("LookUpDetails"),
                    Detail = L10n.Get("LookUpDetailsDescription"),
                    Glyph = "\uE721",
                    Value = () => GameMetadataService.Choices.Match(keys) is { } pick
                        ? pick.Source == GameMetadata.NoSource ? L10n.Get("None") : pick.Title
                        : L10n.Get("Automatic"),
                    Invoke = () => OpenDetailsPicker(g),
                });
            rows.Add(new PadRow
            {
                Label = L10n.Get("WriteYourOwnDescription"),
                Detail = L10n.Get("WriteYourOwnDescriptionDetail"),
                Glyph = "\uE70F",
                Value = () => GameMetadataService.Choices.Description(keys) != null ? L10n.Get("On") : "",
                Invoke = () => EditOwnDescription(g),
            });
            rows.Add(new PadRow
            {
                Label = L10n.Get("ResetDetailsToAutomatic"),
                Glyph = "\uE777",
                Invoke = () =>
                {
                    GameMetadataService.Choices.Clear(g.Key);
                    _gamePage.ReloadDetails(g);
                    _host.CloseAllPanels();
                    _host.ShowToast(L10n.Get("DetailsReset"));
                },
            });
            p.List.SetRows(rows);
            _host.OpenPanel(p);
        }

        private void EditOwnDescription(Game g)
        {
            var panel = (PadPanel)_host.TopPanel!;
            _textEntry.Edit(L10n.Get("WriteYourOwnDescription"), L10n.Get("OwnDescriptionHint"), GameMetadataService.Choices.Description(new[] { g.Key }), value =>
            {
                GameMetadataService.Choices.SetDescription(g.Key, value);
                _gamePage.OwnDescriptionChanged(g);
                panel.List.RefreshValues();
            }, multiline: true);
        }

        /// <summary>
        /// "Look up details": search Steam, Xbox and GOG and pick the game, like the artwork picker. The pick is kept per
        /// game; "No match" leaves the page without store details.
        /// </summary>
        private void OpenDetailsPicker(Game g)
        {
            var grid = new CoverGrid { WidensWithScreen = true }; // a full-screen panel
            grid.SetAspectColumns(3, ArtworkService.LandscapeAspect);
            var searchButton = new Button { Content = L10n.Get("SearchByGameName"), Margin = new Thickness(6, 0, 0, 8) };
            var p = new PadPanel(PanelSide.Full, L10n.Get("ChooseTheGame"), g.Name) { Extra = searchButton };
            p.SetBody(grid);
            p.SetHints(("A", L10n.Get("UseThis")), ("Y", L10n.Get("Search")), ("B", L10n.Get("Back")));

            string? currentSearch = null;
            int searchRequest = 0;
            void EditSearch() => OpenArtworkSearch(currentSearch ?? g.MatchName, query => _ = LoadResultsAsync(query), L10n.Get("LookUpDetails"));
            searchButton.Click += (_, _) => EditSearch();
            p.ExtraInput = b =>
            {
                if (b == PadButton.Y) { EditSearch(); return true; }
                return b != PadButton.B && grid.Handle(b);
            };
            grid.Activated += item =>
            {
                if (item.Tag is not MetadataMatch match || _host.TopPanel != p) return;
                GameMetadataService.Choices.SetMatch(g.Key, match);
                _gamePage.ReloadDetails(g);
                _host.CloseAllPanels();
                _host.ShowToast(L10n.Get("DetailsUpdated"));
            };
            _host.OpenPanel(p);
            _ = LoadResultsAsync(null);

            async Task LoadResultsAsync(string? query)
            {
                int request = ++searchRequest;
                currentSearch = query;
                p.Title = query ?? g.Name;
                grid.SetItems(Array.Empty<CoverItem>(), L10n.Get("LookingForGames"));
                var results = await GameMetadataService.SearchAsync(query ?? g.MatchName);
                if (request != searchRequest || !_host.IsPanelOpen(p)) return;
                var items = new List<CoverItem>();
                foreach (var result in results)
                {
                    var image = result.ImageUrl;
                    items.Add(new CoverItem
                    {
                        Tag = new MetadataMatch(result.Source, result.Id, result.Title),
                        Title = result.Title,
                        // The title under the art is covered once the art loads: the badge names the edition too.
                        Badge = GameMetadataService.StoreName(result.Source) + " · " + result.Title,
                        Artwork = image == null ? null : () => ArtworkService.GetUrlAsync(image, GameMetadataService.ImageCacheKey(image)),
                        DecodeWidth = 600,
                        ArtStretch = Stretch.UniformToFill,
                    });
                }
                if (items.Count > 0)
                    items.Add(new CoverItem { Tag = new MetadataMatch(GameMetadata.NoSource, "", ""), Title = L10n.Get("NoMatch"), Icon = "\uE711" });
                grid.SetItems(items, L10n.Get("NoGamesFoundTryAnotherName"));
            }
        }
    }
}
