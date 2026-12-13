using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Controller panel: the picture page (Settings → Controller, and the in-game menu's Controller tab), the menu of
    /// a label (one button, a group of four, or a device button), the assign page for one slot, and the pages those open
    /// (controller button, keyboard key, map, triggers and reset). Everything goes through <see cref="ControllerMap"/>.
    /// The gamepad side is read and written in <see cref="ControllerMap.PadMap"/>: the In games map and an app's map have
    /// no gamepad map of their own, and an app must never get gamepad settings under its key.
    /// Pages are pushed with <see cref="PushMappingPage"/>: into Settings (breadcrumb, preview pane) or onto the
    /// in-game menu. The shell is reached through <see cref="IShellHost"/>, Settings through <see cref="SettingsSurface"/>;
    /// Settings → Controller and Settings → Desktop controls register in <see cref="ControllerSettingsRows"/> and
    /// <see cref="DesktopControlsSettingsRows"/>.
    /// </summary>
    internal sealed partial class ControllerPages
    {
        /// <summary>The shell: toasts, the in-game menu, and which page the controller drives.</summary>
        private readonly IShellHost _host;

        /// <summary>Settings: the mapping pages open inside it when the in-game menu isn't open.</summary>
        private readonly SettingsSurface _settings;

        public ControllerPages(IShellHost host, SettingsSurface settings)
        {
            _host = host;
            _settings = settings;
        }

        /// <summary>The last key picked for any slot: where the key picker opens for a slot that has no key yet.</summary>
        private static int? _lastPickedKey;

        // ── The picture page ────────────────────────────────────────────

        /// <summary>
        /// Settings → Controller: the picture page, as the category's own page (wide, no preview column). Settings is
        /// Scarlett's own, so as Settings opens (its view is built before it is on the panels) the page opens on the
        /// Global map, unless Settings was opened for the Desktop map; a rebuild or a layout switch keeps the map chosen.
        /// </summary>
        internal PadPanel ControllerCategoryPage()
        {
            if (_settings.Active == null && !ControllerMap.EditingDesktop) ControllerMap.Edit(null);
            return NewPicturePage(inSettings: true);
        }

        /// <summary>
        /// From the in-game menu or Quick access: the picture page for a game's or app's own map, the In games map
        /// (<paramref name="inGames"/>) or the Global map (game null), on the menu.
        /// </summary>
        internal void OpenControllerMap(Game? game, bool inGames = false)
        {
            ControllerMap.Edit(game, inGames);
            var panel = NewPicturePage(inSettings: false);
            PushMappingPage(panel, L10n.Get("ControllerMapping"), null);
        }

        private PadPanel NewPicturePage(bool inSettings)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Controller"), L10n.Get("ControllerMapping"), settingsRows: true);
            // The entry below the picture: triggers, sticks and vibration for a game map or the default; the Desktop map
            // has none of those, and its pointer and sticks page there instead (ControllerPages.Desktop.cs).
            var editor = new ControllerMapEditor
            {
                BottomTitleOf = () => ControllerMap.EditingDesktop ? L10n.Get("PointerAndSticks") : AdjustTitle(),
                BottomValue = () => ControllerMap.EditingDesktop ? DesktopControlsSummary() : AdjustSummary(),
                Touched = panel.RequestFocus,
            };
            // Gyro aiming: its own entry beside the triggers, where the device has a gyroscope (ControllerPages.Gyro.cs).
            if (GyroAimService.SensorPresent) editor.ShowGyro(L10n.Get("GyroAimingExperimental"), GyroSummary, OpenGyroAim);
            editor.Refresh();
            panel.SetBody(editor);
            panel.ExtraInput = editor.Handle;
            panel.FocusChanged = editor.SetActive;
            editor.Invoked += OpenLabelMenu;
            editor.BottomInvoked += () =>
            {
                if (ControllerMap.EditingDesktop) OpenDesktopControls();
                else OpenTriggersAndReset();
            };
            editor.MapRequested += OpenMapChooser;
            editor.ResetRequested += ResetLabel;
            editor.FocusMoved += () => PictureHints(panel, editor, inSettings);
            PictureHints(panel, editor, inSettings);
            return panel;
        }

        /// <summary>The hints follow the focus (a label or the triggers entry) and where the page is shown.</summary>
        private static void PictureHints(PadPanel panel, ControllerMapEditor editor, bool inSettings)
        {
            var hints = new List<(string, string)>();
            bool onFoot = editor.OnBottom || editor.Current?.DeviceGroup != null;
            if (onFoot) hints.Add((editor.FootIsRow ? "↑←→" : "↑", L10n.Get("Move")));
            else hints.Add(("↑↓←→", L10n.Get("Move")));
            hints.Add(("A", L10n.Get(editor.OnBottom ? "Select" : "Change")));
            if (!editor.OnBottom) hints.Add(("X", L10n.Get("Reset")));
            hints.Add(("Y", L10n.Get("ChangeMap")));
            if (!inSettings) hints.Add(("B", L10n.Get("Back")));
            else
            {
                hints.Add(("LB / RB", L10n.Get("SwitchCategory")));
                hints.Add(SettingsSurface.HubLayout ? ("B", L10n.Get("AllSettings")) : ("← / B", L10n.Get("BackToCategories")));
            }
            ApplyHints(panel, hints.ToArray());
        }

        /// <summary>Set a page's own hints: in Settings (re-read through the list's update) and on the panel itself (in-game menu).</summary>
        private static void ApplyHints(PadPanel panel, (string, string)[] hints)
        {
            panel.SettingsHints = hints;
            panel.SetHints(hints);
            panel.List.RefreshValues();
        }

        /// <summary>The triggers entry's second line: both actuation points where the controller takes them.</summary>
        private static string TriggersSummary()
        {
            if (!TriggersAdjustable) return "";
            var (left, right) = TriggerPoints(ControllerMap.PadMap);
            return L10n.Format("TriggersSummary", TriggerRange.Describe(left), TriggerRange.Describe(right));
        }

        /// <summary>
        /// X on a label: its button(s) back to default in the map being edited, secondary functions included (in a game's
        /// map they follow the Global map's again). A group asks first.
        /// </summary>
        private void ResetLabel(ControllerMapEditor.Label label)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            if (label.DeviceButton is { } device)
            {
                UiSound.Play(ElementSoundKind.Invoke);
                ControllerMap.ResetDeviceButton(device);
            }
            else if (label.DeviceGroup is { } group)
                ConfirmMapping(L10n.Format("Reset0", label.Name), L10n.Get("Reset"), () => ResetDeviceButtons(group));
            else if (label.IsGroup) ConfirmMapping(L10n.Format("Reset0", label.Name), L10n.Get("Reset"), () => ResetButtons(label.Buttons));
            else
            {
                UiSound.Play(ElementSoundKind.Invoke);
                ResetButtons(label.Buttons);
            }
        }

        private static void ResetButtons(IEnumerable<GamepadInputId> buttons)
        {
            // The Desktop map: back to its default layout (it has no secondary functions).
            if (ControllerMap.EditingDesktop)
            {
                ControllerMap.ResetDesktop(buttons);
                return;
            }
            var map = ControllerMap.PadMap;
            // In the In games map and in apps the primaries and secondaries are fixed: nothing of theirs to reset there.
            bool locked = ControllerMap.PadLockedReasonKey != null;
            foreach (var id in buttons)
            {
                var primary = ControllerMap.GetPrimary(map, id);
                bool own = map == null ? !primary.IsDefault : !primary.Inherited;
                if (!locked && own && ControllerMap.Changeable(id)) ControllerMap.ClearPrimary(map, id);
                if (!locked && ControllerMap.SecondaryIsOwn(map, id)) ControllerMap.ClearSecondary(map, id);
            }
        }

        /// <summary>The section over what a map holds: "Global", "In games", "In Hades".</summary>
        private static string EditingMapHeader() =>
            ControllerMap.EditingInGames ? L10n.Get("MapInGames")
            : ControllerMap.Editing is { } game ? L10n.Format("InGame0", game.Name) : L10n.Get("MapGlobal");

        /// <summary>What Reset this button does in the map being edited: a game's follows In games, In games follows Global.</summary>
        private static string ResetButtonDescription() => L10n.Get(ControllerMap.Editing != null ? "ResetThisButtonInGameDescription"
            : ControllerMap.EditingInGames ? "ResetThisButtonInGamesMapDescription" : "ResetThisButtonDescription");

        // ── Label menus ─────────────────────────────────────────────────

        private void OpenLabelMenu(ControllerMapEditor.Label label)
        {
            if (label.DeviceButton is { } device) OpenDeviceButtonMenu(device, label.Name);
            else if (label.DeviceGroup is { } group) OpenDeviceGroupMenu(group, label.Name);
            else if (label.IsGroup) OpenGroupMenu(label);
            // A button of the Desktop map has one function and nothing else to set: straight to its choices.
            else if (ControllerMap.EditingDesktop) OpenDesktopAssignPage(label.First);
            else OpenButtonMenu(label.First);
        }

        /// <summary>One button: Primary function, Secondary function (where the device has the layer), Reset this button.</summary>
        private void OpenButtonMenu(GamepadInputId id)
        {
            string name = ControllerMap.ButtonLabel(id);
            var panel = NewMappingPage(name);
            var shape = new List<string>();
            // Offered for this whole visit when no paddle had the role on the way in, so both can be set one after the other.
            bool offerRoles = !ControllerMap.SecondaryLayerActive;
            void Build() => SetRowsKeepingFocus(panel, shape, ButtonMenuRows(id, offerRoles), L10n.Get("SecondaryFunction"));
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, name, ControllerMap.ButtonName(id));
        }

        private List<PadRow> ButtonMenuRows(GamepadInputId id, bool offerRoles)
        {
            var map = ControllerMap.PadMap;
            bool paddle = ControllerMap.GroupOf(id) == ButtonGroup.BackPaddles;
            Func<UIElement> preview = () => ControllerMapArt.Picture(new[] { id });
            var rows = new List<PadRow>
            {
                PadRow.Section(EditingMapHeader()),
                new()
                {
                    Label = L10n.Get("PrimaryFunction"), OpensPage = true,
                    Value = () => ControllerMap.PrimaryText(map, id),
                    Blocked = () => ControllerMap.Options(map, id, MapSlot.Primary).Slot is { Available: false } slot ? L10n.Get(slot.ReasonKey ?? "ButtonNotOnThisDevice") : null,
                    Note = () => PausedNote(map, id),
                    Preview = preview,
                    Invoke = () => OpenAssignPage(id, MapSlot.Primary),
                },
            };
            // A trigger's own menu also holds its actuation point (the same row as on the Adjust triggers page).
            if (TriggersAdjustable && id is GamepadInputId.LT or GamepadInputId.RT)
            {
                rows.Add(PadRow.Section(L10n.Get("TriggersAndReset")));
                rows.Add(TriggerRow(map, id == GamepadInputId.LT));
            }
            // A stick click's menu opens the stick dead zones page on that stick (the same page as from the Adjust page).
            if (id is GamepadInputId.LS or GamepadInputId.RS) rows.AddRange(StickRows(map, onlyLeft: id == GamepadInputId.LS));
            if (ControllerMap.SecondaryRowsShown && !paddle)
            {
                rows.Add(PadRow.Section(L10n.Get("SecondaryFunction")));
                if (offerRoles) rows.AddRange(PaddleRoleRows());
                rows.Add(new PadRow
                {
                    Label = L10n.Get("SecondaryFunction"), OpensPage = true,
                    Value = () => ControllerMap.SecondaryText(map, id),
                    // Why it can't be changed in this map (as the primary), else greyed (with the reason) while no paddle
                    // has the role; the rows above fix that in one press.
                    Blocked = () => SecondaryBlocked(ControllerMap.Options(map, id, MapSlot.Secondary)),
                    Note = () => ControllerMap.Options(map, id, MapSlot.Secondary).NoteKey is { } note ? L10n.Get(note) : null,
                    Preview = preview,
                    Invoke = () => OpenAssignPage(id, MapSlot.Secondary),
                });
            }
            if (ControllerMap.ChipRemapping && paddle && ControllerMap.Changeable(id))
            {
                // The paddle's role, on or off right here; either paddle or both can have it, the same in every map.
                rows.Add(PadRow.Section(L10n.Get("SecondaryFunction")));
                rows.Add(new PadRow
                {
                    Label = L10n.Get(id == GamepadInputId.BackLeft ? "SetLeftPaddleToSecondaryFunction" : "SetRightPaddleToSecondaryFunction"),
                    Detail = L10n.Get("SecondaryFunctionPaddleDescription"),
                    IsOn = () => ControllerMap.IsSecondaryPaddle(id),
                    Adjust = _ => ControllerMap.SetPaddleRole(id, !ControllerMap.IsSecondaryPaddle(id)),
                    Preview = preview,
                });
                // Whether the game still gets the other buttons' own press while the paddle is held (experimental).
                rows.Add(new PadRow
                {
                    Label = L10n.Get("SecondaryHideOwnPress"),
                    Detail = L10n.Get("SecondaryHideOwnPressDescription"),
                    IsOn = () => ControllerMap.SecondaryHidesOwnPress,
                    Adjust = _ => ControllerMap.SetSecondaryHidesOwnPress(!ControllerMap.SecondaryHidesOwnPress),
                    Preview = preview,
                });
            }
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ResetThisButton"), Glyph = "",
                Detail = ResetButtonDescription(),
                Preview = preview,
                Invoke = () => ResetButtons(new[] { id }),
            });
            return rows;
        }

        /// <summary>Why a secondary can't be changed in the map being edited, else why it is greyed (no paddle has the role), else null.</summary>
        private static string? SecondaryBlocked(SlotOptions options) =>
            !options.Slot.Available ? L10n.Get(options.Slot.ReasonKey ?? "ButtonNotOnThisDevice")
            : options.InactiveReasonKey is { } reason ? L10n.Get(reason) : null;

        /// <summary>A paddle set to Secondary function keeps its own function for when the role is removed.</summary>
        private static string? PausedNote(Game? map, GamepadInputId id) =>
            ControllerMap.GetPrimary(map, id).Paused is { Kind: not FunctionKind.Default and not FunctionKind.Nothing } paused
                ? L10n.Format("PausedFunction0", ControllerMap.FunctionName(id, MapSlot.Primary, paused)) : null;

        /// <summary>
        /// "Set M2 to Secondary function" / M1, for each paddle that doesn't have the role yet: the fix for greyed
        /// secondary functions, one press away. Setting one leaves the other's row, so both can be set.
        /// </summary>
        private static IEnumerable<PadRow> PaddleRoleRows()
        {
            // The chip's paddles only: a Legion Go's back buttons get the role on their own page.
            if (!ControllerMap.ChipRemapping) yield break;
            foreach (var paddle in new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight })
                if (ControllerMap.Changeable(paddle) && !ControllerMap.IsSecondaryPaddle(paddle))
                    yield return new PadRow
                    {
                        Label = L10n.Get(paddle == GamepadInputId.BackLeft ? "SetLeftPaddleToSecondaryFunction" : "SetRightPaddleToSecondaryFunction"),
                        Glyph = "",
                        Preview = () => ControllerMapArt.Picture(new[] { paddle }),
                        Invoke = () => ControllerMap.SetPaddleRole(paddle, true),
                    };
        }

        /// <summary>A group (A B X Y, the D-pad): one row per button with its Primary and Secondary cells.</summary>
        private void OpenGroupMenu(ControllerMapEditor.Label label)
        {
            var panel = NewMappingPage(label.Name);
            var table = new ControllerSlotTable { Touched = panel.RequestFocus };
            // Offered for this whole visit when no paddle had the role on the way in, so both can be set one after the other.
            bool offerRoles = ControllerMap.ChipRemapping && !ControllerMap.SecondaryLayerActive;
            void Build()
            {
                if (ControllerMap.EditingDesktop)
                {
                    BuildDesktopGroup(table, label);
                    return;
                }
                var map = ControllerMap.PadMap;
                bool layer = ControllerMap.SecondaryRowsShown, active = ControllerMap.SecondaryLayerActive;
                var slots = label.Buttons.Select(id =>
                {
                    var primary = ControllerMap.Options(map, id, MapSlot.Primary);
                    var secondary = ControllerMap.Options(map, id, MapSlot.Secondary);
                    return new ControllerSlotTable.SlotRow(id, ControllerMap.ButtonLabel(id),
                        ControllerMap.PrimaryText(map, id), !ControllerMap.GetPrimary(map, id).IsDefault,
                        primary.Slot.Available ? null : L10n.Get(primary.Slot.ReasonKey ?? "ButtonNotOnThisDevice"),
                        ControllerMap.SecondaryText(map, id), ControllerMap.HasSecondary(map, id), SecondaryBlocked(secondary));
                }).ToList();
                var actions = new List<ControllerSlotTable.ActionRow>();
                if (offerRoles)
                    actions.AddRange(PaddleRoleRows().Select(row => new ControllerSlotTable.ActionRow(row.Label, row.Glyph!, row.Invoke!)));
                actions.Add(new ControllerSlotTable.ActionRow(L10n.Get("ResetTheseButtons"), "",
                    () => ConfirmMapping(L10n.Format("Reset0", label.Name), L10n.Get("Reset"), () => ResetButtons(label.Buttons))));
                // Said once, under the buttons: why the secondary cells are greyed, that another app has the paddles (Scarlett
                // writes nothing to the controller then), or the layer's known limit.
                string? note = !layer ? null
                    : L10n.Get(!active ? "SecondaryInactive"
                        : ControllerMap.ChipRemapping && Scarlett.Services.Power.PowerService.ThirdPartyHasButtons ? "SecondaryAppInControl" : ControllerMap.SecondaryLimitKey);
                table.SetContent(slots, actions, note, layer);
            }
            Build();
            RebuildOnChange(table, Build);
            table.CellInvoked += OpenAssignPage;
            panel.Preview = () => ControllerMapArt.Picture(table.FocusedButton is { } focused ? new[] { focused } : label.Buttons);
            var hints = new List<(string, string)> { ("↑↓←→", L10n.Get("Move")), ("A", L10n.Get("Change")) };
            if (!_host.GameMenuOpen) hints.Add(("LB / RB", L10n.Get("SwitchCategory")));
            hints.Add(("B", L10n.Get("Back")));

            if (_host.GameMenuOpen)
            {
                // The in-game menu has no preview pane: the picture beside the table.
                var preview = new ContentControl { VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var columns = new Grid { ColumnSpacing = 24 };
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                columns.Children.Add(table);
                Grid.SetColumn(preview, 1);
                columns.Children.Add(preview);
                panel.SetBody(columns);
                void Redraw() => preview.Content = panel.Preview?.Invoke();
                table.FocusMoved += Redraw;
                Redraw();
            }
            else panel.SetBody(table);
            // In Settings the preview pane redraws on the list's update.
            table.FocusMoved += () => panel.List.RefreshValues();
            panel.ExtraInput = table.Handle;
            ApplyHints(panel, hints.ToArray());
            PushMappingPage(panel, label.Name,
                L10n.Get(ControllerMap.SecondaryRowsShown && !ControllerMap.EditingDesktop ? "GroupMenuDescription" : "GroupMenuDescriptionPrimary"));
        }

        // ── Assign page ─────────────────────────────────────────────────

        /// <summary>
        /// What one slot of a button does: quick choices first (use default, default, nothing, Secondary function for a
        /// paddle's primary), then by kind (controller button, keyboard, Windows action), as <see cref="ControllerMap.Options"/>
        /// allows; what it doesn't allow is greyed with the reason. The current choice is ticked. A pick applies and goes
        /// back to the label's menu.
        /// </summary>
        private void OpenAssignPage(GamepadInputId id, MapSlot slot)
        {
            // The Desktop map has one slot per button and choices of its own (ControllerPages.Desktop.cs).
            if (ControllerMap.EditingDesktop)
            {
                OpenDesktopAssignPage(id);
                return;
            }
            var map = ControllerMap.PadMap;
            var options = ControllerMap.Options(map, id, slot);
            bool primary = slot == MapSlot.Primary, paddle = ControllerMap.GroupOf(id) == ButtonGroup.BackPaddles;
            string title = L10n.Format(primary ? "0PrimaryFunction" : "0SecondaryFunction", ControllerMap.ButtonLabel(id));
            var panel = NewMappingPage(title);
            Func<UIElement> preview = () => ControllerMapArt.Picture(new[] { id });

            // What the slot does now. A game map's button that follows the default map ticks only "Use default".
            var state = ControllerMap.GetPrimary(map, id);
            var current = primary ? state.Function : ControllerMap.GetSecondary(map, id);
            bool inherited = primary ? state.Inherited : ControllerMap.SecondaryInherited(map, id);
            bool Is(FunctionKind kind) => !inherited && current.Kind == kind;
            string? Reason(Availability a) => a.Available ? null : L10n.Get(a.ReasonKey ?? "ButtonNotOnThisDevice");

            void Pick(ButtonFunction function)
            {
                bool done = primary ? ControllerMap.SetPrimary(map, id, function) : ControllerMap.SetSecondary(map, id, function);
                if (!done) DebugLogger.Log($"[Controller] {id} {slot} can't take {function.Kind}");
                panel.Back?.Invoke();
            }

            PadRow Choice(string label, bool ticked, Availability available, Action pick, string? detail = null) => new()
            {
                Label = label, Detail = detail,
                Value = () => ticked ? "✓" : "",
                Blocked = Reason(available) is { } reason ? () => reason : null,
                Preview = preview,
                Invoke = pick,
            };

            var rows = new List<PadRow>();
            // A game's map: follow the default (Global) map for this slot, primary or secondary alike.
            if (map is { } game)
                rows.Add(Choice(L10n.Format("UseDefault0", primary ? ControllerMap.PrimaryText(null, id) : ControllerMap.SecondaryText(null, id)),
                    inherited, options.UseDefault, () =>
                    {
                        if (primary) ControllerMap.UsePrimaryDefault(game, id);
                        else ControllerMap.UseSecondaryDefault(game, id);
                        panel.Back?.Invoke();
                    }, L10n.Get("UseDefaultDescription")));
            // A paddle's default is to send nothing, so it only gets "Nothing"; a secondary's default is nothing too.
            if (primary && !paddle)
                rows.Add(Choice(ControllerMap.FunctionName(id, slot, ButtonFunction.Default), Is(FunctionKind.Default), options.Default,
                    () => Pick(ButtonFunction.Default)));
            if (primary)
                rows.Add(Choice(L10n.Get("Nothing"), Is(FunctionKind.Nothing) || (paddle && Is(FunctionKind.Default)), options.Nothing,
                    () => Pick(ButtonFunction.None)));
            else
                rows.Add(Choice(L10n.Get("Nothing"), Is(FunctionKind.Default) || Is(FunctionKind.Nothing), options.Default,
                    () => Pick(ButtonFunction.Default)));
            if (primary && paddle)
                rows.Add(Choice(L10n.Get("SecondaryFunction"), Is(FunctionKind.SecondaryFunction), options.SecondaryFunction,
                    () => Pick(ButtonFunction.Secondary), L10n.Get("SecondaryFunctionPaddleDescription")));

            rows.Add(PadRow.Section(L10n.Get("ChooseByKind")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ControllerButton"), OpensPage = true,
                Value = () => Is(FunctionKind.ControllerButton) ? ControllerMap.FunctionName(id, slot, current) + "  ✓" : "",
                Blocked = Reason(options.ControllerButton) is { } noButton ? () => noButton : null,
                Detail = L10n.Get("ControllerButtonDescription"),
                Preview = preview,
                Invoke = () => OpenOutputPicker(id, panel),
            });
            rows.Add(new PadRow
            {
                Label = L10n.Get("KeyboardKeyOrCombination"), OpensPage = true,
                Value = () => Is(FunctionKind.Keyboard) ? ControllerMap.KeyName(current.Key) + "  ✓" : "",
                Blocked = Reason(options.Keyboard) is { } noKey ? () => noKey : null,
                Detail = primary && options.NoteKey is { } keyNote ? L10n.Get(keyNote) : null,
                Preview = preview,
                Invoke = () => OpenKeyPickerFor(id, slot, panel),
            });
            if (options.WindowsAction.Available)
            {
                rows.Add(PadRow.Section(L10n.Get("WindowsAction")));
                foreach (var action in ControllerMap.WindowsActions)
                    rows.Add(Choice(ControllerMap.ActionName(action), Is(FunctionKind.WindowsAction) && ControllerMap.DisplayedAction(current.Action) == action,
                        options.WindowsAction, () => Pick(ButtonFunction.Windows(action))));
            }
            else
                rows.Add(new PadRow { Label = L10n.Get("WindowsAction"), Blocked = () => Reason(options.WindowsAction), Preview = preview });

            int focus = Math.Max(0, rows.FindIndex(row => row.Value?.Invoke() is { } value && value.EndsWith("✓")));
            panel.List.SetRows(rows, focus);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            string? note = !primary && options.NoteKey is { } secondaryNote ? L10n.Get(secondaryNote) : null;
            PushMappingPage(panel, title, note ?? ControllerMap.ButtonName(id));
        }

        /// <summary>Another controller button for a primary: the outputs the controller can send, the current one ticked.</summary>
        private void OpenOutputPicker(GamepadInputId id, PadPanel assign)
        {
            var map = ControllerMap.PadMap;
            var options = ControllerMap.Options(map, id, MapSlot.Primary);
            var state = ControllerMap.GetPrimary(map, id);
            string title = L10n.Format("0Sends", ControllerMap.ButtonLabel(id));
            var panel = NewMappingPage(title);
            var rows = options.Outputs.Select(output =>
            {
                bool ticked = !state.Inherited && state.Function.Kind == FunctionKind.ControllerButton && state.Function.Button == output;
                return new PadRow
                {
                    Label = output == id ? ControllerMap.ButtonLabel(output) + L10n.Get("ItselfSuffix") : ControllerMap.ButtonLabel(output),
                    Value = () => ticked ? "✓" : "",
                    Preview = () => ControllerMapArt.Picture(new[] { id }),
                    Invoke = () =>
                    {
                        ControllerMap.SetPrimary(map, id, ButtonFunction.Controller(output));
                        panel.Back?.Invoke();
                        assign.Back?.Invoke();
                    },
                };
            }).ToList();
            panel.List.SetRows(rows, Math.Max(0, rows.FindIndex(row => row.Value?.Invoke() == "✓")));
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, L10n.Get("TheGameSeesThisButtonInstead"));
        }

        /// <summary>
        /// A key or combination for a slot, on the on-screen keyboard: it opens on the slot's key (its modifiers held), or
        /// on the last key picked. A pick applies and goes back to the label's menu. The hints follow the cursor and the
        /// held modifiers, so A and X always say what they would do.
        /// </summary>
        private void OpenKeyPickerFor(GamepadInputId id, MapSlot slot, PadPanel assign)
        {
            var map = ControllerMap.PadMap;
            // The Desktop map's assign page opens the same picker; the key goes to that map's one slot.
            bool desktop = ControllerMap.EditingDesktop;
            bool primary = slot == MapSlot.Primary;
            int? Current()
            {
                if (desktop)
                {
                    var own = ControllerMap.GetDesktop(id);
                    return DesktopMap.KindOf(own) == DesktopFunctionKind.Key ? own.Key : null;
                }
                var function = primary ? ControllerMap.GetPrimary(map, id).Function : ControllerMap.GetSecondary(map, id);
                return function.Kind == FunctionKind.Keyboard ? function.Key : null;
            }
            string title = desktop ? DesktopAssignTitle(id)
                : L10n.Format(primary ? "0PrimaryFunction" : "0SecondaryFunction", ControllerMap.ButtonLabel(id));
            string note = !desktop && primary && ControllerMap.Options(map, id, slot).NoteKey is { } noteKey ? L10n.Get(noteKey) + " " : "";
            OpenKeyPicker(title, Current, () => ControllerMapArt.Picture(new[] { id }),
                key => desktop ? ControllerMap.SetDesktop(id, DesktopMap.Key(key))
                    : primary ? ControllerMap.SetPrimary(map, id, ButtonFunction.Keyboard(key))
                    : ControllerMap.SetSecondary(map, id, ButtonFunction.Keyboard(key)),
                assign, note + L10n.Get("ForACombinationPickAModifierFirst"));
        }

        /// <summary>The key picker page: <paramref name="apply"/> takes the key picked (false: it couldn't), then back to the label's menu.</summary>
        private void OpenKeyPicker(string title, Func<int?> current, Func<UIElement> preview, Func<int, bool> apply, PadPanel assign, string detail)
        {
            // Picking a key maps it at once: a theme preview opens no picker (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var panel = NewMappingPage(title);
            var picker = new KeyPicker(current, _lastPickedKey) { Margin = new Thickness(4, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top, Touched = panel.RequestFocus };
            panel.SetBody(picker);
            panel.Preview = preview;
            void Hints()
            {
                var hints = new List<(string, string)> { ("✥", L10n.Get("Move")), ("A", picker.PickHint) };
                if (picker.SaveHeldHint is { } saveHeld) hints.Add(("X", saveHeld));
                hints.Add(("LT / RT", L10n.Get("MoreKeys")));
                hints.Add(("B", L10n.Get("Back")));
                ApplyHints(panel, hints.ToArray());
            }
            Hints();
            picker.Picked += key =>
            {
                if (apply(key)) _lastPickedKey = KeyCombo.Key(key);
                panel.Back?.Invoke();
                assign.Back?.Invoke();
            };
            picker.Moved += Hints;
            // A on Ctrl, Shift, Alt or Win holds it with the next key picked; B is left to the page.
            panel.ExtraInput = button => button != PadButton.B && picker.Handle(button);
            PushMappingPage(panel, title, detail);
        }

        // ── Device buttons ──────────────────────────────────────────────

        /// <summary>
        /// A device button (Command Center, Library, Legion L…): its press, hold and secondary function (where the device
        /// has one) in the map being edited, and Reset this button.
        /// </summary>
        private void OpenDeviceButtonMenu(string button, string name)
        {
            var panel = NewMappingPage(name);
            var shape = new List<string>();
            // Offered for this whole visit when no paddle had the role on the way in, as on a gamepad button's menu.
            bool offerRoles = !ControllerMap.SecondaryLayerActive;
            void Build() => SetRowsKeepingFocus(panel, shape, DeviceButtonMenuRows(button, offerRoles), L10n.Get("SecondaryFunction"));
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, name, L10n.Get("DeviceButtons"));
        }

        private List<PadRow> DeviceButtonMenuRows(string button, bool offerRoles)
        {
            // The device buttons aren't on the picture: nothing to light.
            Func<UIElement> preview = () => ControllerMapArt.Picture(Array.Empty<GamepadInputId>());
            static string? Reason(Availability a) => a.Available ? null : L10n.Get(a.ReasonKey ?? "ButtonNotOnThisDevice");
            var rows = new List<PadRow> { PadRow.Section(EditingMapHeader()) };
            foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold })
            {
                if (!ControllerMap.DeviceSlotShown(button, slot)) continue;
                string label = L10n.Get(slot == DeviceSlot.Press ? "DevicePress" : "DeviceHold");
                if (slot == DeviceSlot.Hold && ControllerMap.DeviceHoldIsFixed(button))
                {
                    // The device types Ctrl+Alt+Del on this hold itself: said, not offered.
                    rows.Add(new PadRow
                    {
                        Label = label, Fact = true, Value = () => "Ctrl+Alt+Del",
                        Detail = L10n.Get("HoldCommandCenterCtrlAltDel"), Preview = preview,
                    });
                    continue;
                }
                rows.Add(new PadRow
                {
                    Label = label, OpensPage = true,
                    Value = () => ControllerMap.DeviceSlotText(button, slot),
                    Blocked = () => Reason(ControllerMap.DeviceSlotAvailable(button, slot)),
                    // That press is the only button for the in-game menu on the device.
                    Note = () => ControllerMap.DeviceSlotNoteKey(button, slot) is { } note ? L10n.Get(note) : null,
                    Preview = preview,
                    Invoke = () => OpenDeviceAssignPage(button, slot),
                });
            }
            if (ControllerMap.DeviceSlotShown(button, DeviceSlot.Secondary))
            {
                rows.Add(PadRow.Section(L10n.Get("SecondaryFunction")));
                if (offerRoles && ControllerMap.DeviceSlotAvailable(button, DeviceSlot.Secondary).Available) rows.AddRange(PaddleRoleRows());
                rows.Add(new PadRow
                {
                    Label = L10n.Get("SecondaryFunction"), OpensPage = true,
                    Value = () => ControllerMap.DeviceSlotText(button, DeviceSlot.Secondary),
                    // Why it can't be set here at all, else greyed (with the reason) while no paddle has the role.
                    Blocked = () => Reason(ControllerMap.DeviceSlotAvailable(button, DeviceSlot.Secondary))
                        ?? (ControllerMap.DeviceSlotInactiveReasonKey(DeviceSlot.Secondary) is { } inactive ? L10n.Get(inactive) : null),
                    Preview = preview,
                    Invoke = () => OpenDeviceAssignPage(button, DeviceSlot.Secondary),
                });
            }
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ResetThisButton"), Glyph = "\uE777",
                Detail = ResetButtonDescription(),
                Preview = preview,
                Invoke = () => ControllerMap.ResetDeviceButton(button),
            });
            return rows;
        }

        /// <summary>
        /// What one slot of a device button does: in a game's or app's map first "Use In games" (in the In games map,
        /// "Use Global"), then "Windows" (the Xbox button only: what Windows does with it), nothing, a controller button
        /// (only for the press of a back button the controller itself can send as one), one of Scarlett's actions, a
        /// Windows action, or a key or combination. The current choice is ticked; a pick applies and goes back to the
        /// button's menu.
        /// </summary>
        private void OpenDeviceAssignPage(string button, DeviceSlot slot)
        {
            string name = ControllerMap.DeviceButtonName(button);
            string title = L10n.Format(slot switch { DeviceSlot.Press => "0Press", DeviceSlot.Hold => "0Hold", _ => "0SecondaryFunction" }, name);
            var panel = NewMappingPage(title);
            Func<UIElement> preview = () => ControllerMapArt.Picture(Array.Empty<GamepadInputId>());

            // What the slot does now. A slot that follows the map before it ticks only "Use In games" / "Use Global".
            var state = ControllerMap.GetDeviceSlot(button, slot);
            var current = state.Function;
            bool own = !state.Inherited;

            // As the panel names it: with "Open Quick access instead of Game Bar" on, a slot saved as Game Bar, the
            // widget or (the Xbox button's press) Windows is ticked as Quick access, which is what it opens.
            var shown = ControllerMap.DisplayedDeviceFunction(current, slot);
            var choices = ControllerMap.DeviceChoicesFor(button, slot);
            // A back button's press can be the Secondary function role instead (a Legion Go's): ticked alone while it is.
            bool roleOffered = slot == DeviceSlot.Press && ControllerMap.DeviceButtonCanBeLayer(button);
            bool role = roleOffered && ControllerMap.DeviceButtonIsLayer(button);
            own &= !role;

            void Pick(DeviceFunction function)
            {
                // The choice it already shows as: nothing is rewritten (a Game Bar saved under Quick access stays Game Bar).
                // Any choice takes the role away.
                if (own && shown == function) { panel.Back?.Invoke(); return; }
                if (!ControllerMap.SetDeviceSlot(button, slot, function)) DebugLogger.Log($"[Controller] {button} {slot} can't take {function}");
                panel.Back?.Invoke();
            }

            PadRow Choice(string label, bool ticked, Action pick, string? detail = null) => new()
            {
                Label = label,
                Detail = detail,
                Value = () => ticked ? "✓" : "",
                Preview = preview,
                Invoke = pick,
            };

            var rows = new List<PadRow>();
            if (ControllerMap.DeviceSlotCanInherit(slot))
            {
                string use = ControllerMap.EditingInGames ? "UseGlobal0" : "UseInGames0";
                rows.Add(Choice(L10n.Format(use, ControllerMap.DeviceInheritedText(button, slot)), state.Inherited && !role, () =>
                {
                    ControllerMap.ResetDeviceSlot(button, slot);
                    panel.Back?.Invoke();
                }));
            }
            if (choices.Windows)
                rows.Add(Choice(ControllerMap.DeviceFunctionName(DeviceFunction.LeftToWindows, slot), own && shown.IsWindows,
                    () => Pick(DeviceFunction.LeftToWindows), L10n.Get(slot == DeviceSlot.Hold ? "XboxHoldWindowsDescription" : "XboxPressWindowsDescription")));
            rows.Add(Choice(L10n.Get("Nothing"), own && shown.IsNothing, () => Pick(DeviceFunction.None)));
            if (roleOffered)
                rows.Add(Choice(L10n.Get("SecondaryFunction"), role, () =>
                {
                    if (!role && !ControllerMap.SetDeviceLayerButton(button, true)) DebugLogger.Log($"[Controller] {button} can't take the Secondary function role");
                    panel.Back?.Invoke();
                }, L10n.Get("SecondaryBackButtonDescription") + " " + L10n.Get("SecondaryBackButtonNote")));
            if (choices.ControllerButtons.Count > 0)
            {
                // Set inside the controller (ControllerMap.BackButtonRemap): the back buttons page says how that works.
                rows.Add(PadRow.Section(L10n.Get("ControllerButton")));
                foreach (var pad in choices.ControllerButtons)
                    rows.Add(Choice(ControllerMap.DeviceFunctionName(DeviceFunction.Controller(pad), slot), own && shown.IsPad && shown.Pad == pad,
                        () => Pick(DeviceFunction.Controller(pad))));
            }
            rows.Add(PadRow.Section(L10n.Get("ScarlettAction")));
            foreach (var action in choices.ScarlettActions)
                rows.Add(Choice(ControllerMap.DeviceFunctionName(DeviceFunction.Of(action), slot), own && !shown.IsKey && shown.Action == action,
                    () => Pick(DeviceFunction.Of(action))));
            rows.Add(PadRow.Section(L10n.Get("WindowsAction")));
            foreach (var action in choices.WindowsActions)
                rows.Add(Choice(ControllerMap.ActionName(action), own && !shown.IsKey && shown.Action == action,
                    () => Pick(DeviceFunction.Of(action))));
            rows.Add(PadRow.Section(L10n.Get("KeyboardSection")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("KeyboardKeyOrCombination"), OpensPage = true,
                Value = () => own && current.IsKey ? ControllerMap.KeyName(current.Key) + "  ✓" : "",
                Detail = DeviceKeyDetail(button),
                Preview = preview,
                Invoke = () => OpenDeviceKeyPicker(button, slot, title, panel),
            });

            int focus = Math.Max(0, rows.FindIndex(row => row.Value?.Invoke() is { } value && value.EndsWith("✓")));
            panel.List.SetRows(rows, focus);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, name);
        }

        /// <summary>A key or combination for a device button's slot (see <see cref="OpenKeyPicker"/>).</summary>
        private void OpenDeviceKeyPicker(string button, DeviceSlot slot, string title, PadPanel assign)
        {
            int? Current() => ControllerMap.GetDeviceSlot(button, slot).Function is { IsKey: true } function ? function.Key : null;
            OpenKeyPicker(title, Current, () => ControllerMapArt.Picture(Array.Empty<GamepadInputId>()),
                key => ControllerMap.SetDeviceSlot(button, slot, DeviceFunction.Keyboard(key)),
                assign, DeviceKeyDetail(button) + " " + L10n.Get("ForACombinationPickAModifierFirst"));
        }

        /// <summary>How a key on this device button is sent: held with the button (the back buttons), or tapped once per press.</summary>
        private static string DeviceKeyDetail(string button) => L10n.Get(ControllerMap.DeviceKeyHeld(button) ? "DeviceKeyHeldWithButton" : "DeviceKeyTappedOnce");

        /// <summary>
        /// The device's back buttons (a Legion Go's Y1–Y3, M1–M3, wheel click), from their one label on the picture page:
        /// a row per button with its press in the map being edited, which opens that press's choices (they have no other
        /// slot), and Reset these buttons. Where some can be controller buttons, the page's note says that is set inside
        /// the controller.
        /// </summary>
        private void OpenDeviceGroupMenu(IReadOnlyList<string> group, string name)
        {
            var panel = NewMappingPage(name);
            var shape = new List<string>();
            Func<UIElement> preview = () => ControllerMapArt.Picture(Array.Empty<GamepadInputId>());
            static string? Reason(Availability a) => a.Available ? null : L10n.Get(a.ReasonKey ?? "ButtonNotOnThisDevice");
            List<PadRow> Rows()
            {
                var rows = new List<PadRow> { PadRow.Section(EditingMapHeader()) };
                foreach (var button in group)
                    rows.Add(new PadRow
                    {
                        // A button with the Secondary function role reads "Secondary function" (DeviceSlotText).
                        Label = ControllerMap.DeviceButtonName(button), OpensPage = true,
                        Value = () => ControllerMap.DeviceSlotText(button, DeviceSlot.Press),
                        Blocked = () => Reason(ControllerMap.DeviceSlotAvailable(button, DeviceSlot.Press)),
                        Preview = preview,
                        Invoke = () => OpenDeviceAssignPage(button, DeviceSlot.Press),
                    });
                // Once a back button has the role: the others' secondary functions in the map being edited, as Legion L and
                // R have theirs.
                var secondaries = group.Where(button => ControllerMap.DeviceSlotShown(button, DeviceSlot.Secondary)).ToList();
                if (secondaries.Count > 0)
                {
                    rows.Add(PadRow.Section(L10n.Get("SecondaryFunction")));
                    foreach (var button in secondaries)
                        rows.Add(new PadRow
                        {
                            Label = L10n.Format("0SecondaryFunction", ControllerMap.DeviceButtonName(button)), OpensPage = true,
                            Value = () => ControllerMap.DeviceSlotText(button, DeviceSlot.Secondary),
                            Blocked = () => Reason(ControllerMap.DeviceSlotAvailable(button, DeviceSlot.Secondary)),
                            Preview = preview,
                            Invoke = () => OpenDeviceAssignPage(button, DeviceSlot.Secondary),
                        });
                }
                rows.Add(PadRow.Section(L10n.Get("Reset")));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("ResetTheseButtons"), Glyph = "\uE777",
                    Detail = ResetButtonDescription(),
                    Preview = preview,
                    Invoke = () => ConfirmMapping(L10n.Format("Reset0", name), L10n.Get("Reset"), () => ResetDeviceButtons(group)),
                });
                return rows;
            }
            void Build() => SetRowsKeepingFocus(panel, shape, Rows(), null);
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            // Where some can be controller buttons: that they are set inside the controller, and when.
            string detail = L10n.Get("DeviceBackButtonsDescription");
            if (ControllerMap.DeviceHasControllerButtons && ControllerMap.BackButtonRemap?.NoteKey is { } note) detail += " " + L10n.Get(note);
            PushMappingPage(panel, name, detail);
        }

        /// <summary>Several device buttons back to default in the map being edited (<see cref="ControllerMap.ResetDeviceButton"/>).</summary>
        private static void ResetDeviceButtons(IEnumerable<string> buttons)
        {
            foreach (var button in buttons) ControllerMap.ResetDeviceButton(button);
        }

        // ── Map, triggers and reset ─────────────────────────────────────

        /// <summary>
        /// Y on the picture page: the base maps, including Desktop in Settings, then games and apps. Within each
        /// group, maps with overrides come first, with the running and most recently played entries at the top.
        /// </summary>
        private void OpenMapChooser()
        {
            var panel = NewMappingPage(L10n.Get("ChooseAMap"));
            var maps = ControllerMap.Maps();
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("BaseMaps")) };
            rows.AddRange(maps.Where(entry => entry.Game == null).Select(MapRow));
            // The Desktop map, for apps that aren't games. Not in the in-game menu: there the maps are for the game.
            bool desktop = ControllerMap.EditingDesktop;
            if (!_host.GameMenuOpen)
            {
                rows.Add(new PadRow
                {
                    Label = L10n.Get("DesktopMap"),
                    Glyph = desktop ? "" : null,
                    PreviewDetail = L10n.Get("DesktopMapDescription"),
                    Value = () => ControllerMap.DesktopChangeCount() is var n && n > 0 ? L10n.Format("0Changed", n) : "",
                    Invoke = () =>
                    {
                        ControllerMap.EditingDesktop = true;
                        panel.Back?.Invoke();
                    },
                });
            }
            AddGroup(app: false, "GamesWithTheirOwnMap", "MakeAMapForAGame");
            if (maps.Any(entry => entry.Game is { IsApp: true })) AddGroup(app: true, "AppsWithTheirOwnMap", "MakeAMapForAnApp");
            // Clearing a map lives here too, next to the maps themselves.
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(desktop ? ClearDesktopMapRow() : new PadRow
            {
                Label = L10n.Get("ClearThisMap"),
                Detail = L10n.Get("ClearThisMapDescription"),
                Value = () => L10n.Format("0Changed", ControllerMap.EditingChangeCount),
                Invoke = () => ConfirmMapping(L10n.Format("Clear0", ControllerMap.EditingTitle), L10n.Get("Clear"), ControllerMap.ClearEditing),
            });
            panel.List.SetRows(rows, Math.Max(0, rows.FindIndex(row => row.Glyph == "")));
            PushMappingPage(panel, L10n.Get("ChooseAMap"), L10n.Get("PickTheDefaultMapOrAGame"));

            void AddGroup(bool app, string ownKey, string makeKey)
            {
                rows.Add(PadRow.Section(L10n.Get(ownKey)));
                var own = maps.Where(entry => entry.Game is { } game && game.IsApp == app && entry.HasOwnMap).ToList();
                if (own.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NoneYet"), Enabled = false });
                rows.AddRange(own.Select(MapRow));
                rows.Add(PadRow.Section(L10n.Get(makeKey)));
                rows.AddRange(maps.Where(entry => entry.Game is { } game && game.IsApp == app && !entry.HasOwnMap).Select(MapRow));
            }

            PadRow MapRow(MapEntry entry) => new()
            {
                Label = entry.Game?.Name ?? L10n.Get(entry.InGames ? "MapInGames" : "MapGlobal"),
                Glyph = entry.IsEditing ? "" : null,
                // Under Global, also why its gamepad buttons only change in games.
                PreviewDetail = entry.Game != null ? L10n.SourceLabel(entry.Game)
                    : entry.InGames ? L10n.Get("MapInGamesDescription") : L10n.Get("MapGlobalDescription") + " " + L10n.Get("MapGlobalPadNote"),
                Value = () => string.Join("  ·  ", new[]
                {
                    entry.IsRunning ? L10n.Get("Running") : null,
                    entry.Game is { IsApp: false } game && ControllerMap.DesktopInGame(game) ? L10n.Get("DesktopControls") : null,
                    entry.Changes > 0 ? L10n.Format("0Changed", entry.Changes) : null,
                }.Where(part => part != null)),
                Invoke = () =>
                {
                    ControllerMap.Edit(entry.Game, entry.InGames);
                    panel.Back?.Invoke();
                },
            };
        }

        /// <summary>
        /// Below the picture: trigger actuation, stick dead zones, vibration and the touchpad (where the controller takes
        /// them), the built-in controls while another controller is connected (where they can be switched) and Clear this map.
        /// </summary>
        private void OpenTriggersAndReset()
        {
            string title = AdjustTitle();
            var panel = NewMappingPage(title);
            PreviewFeelWhileShown(panel);
            var shape = new List<string>();
            void Build()
            {
                var map = ControllerMap.PadMap;
                var rows = TriggerRows(map).ToList();
                rows.AddRange(StickRows(map));
                rows.AddRange(VibrationRows(map));
                // The touchpad is one switch for the device, the same in every map; so is turning the built-in controls off
                // while another controller is connected.
                rows.AddRange(TouchpadRows());
                rows.AddRange(OtherControllerRows());
                // A game's map: desktop controls may stand in for it (the same switch as in the game's options).
                if (map != null)
                {
                    rows.Add(PadRow.Section(L10n.Get("DesktopControls")));
                    rows.Add(DesktopInGameRow(map));
                }
                rows.Add(PadRow.Section(L10n.Get("Reset")));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("ClearThisMap"), Glyph = "",
                    Detail = L10n.Get("ClearThisMapDescription"),
                    Value = () => L10n.Format("0Changed", ControllerMap.EditingChangeCount),
                    Invoke = () => ConfirmMapping(L10n.Format("Clear0", ControllerMap.EditingTitle), L10n.Get("Clear"), ControllerMap.ClearEditing),
                });
                SetRowsKeepingFocus(panel, shape, rows, null);
            }
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, ControllerMap.EditingTitle);
        }

        // ── Helpers ─────────────────────────────────────────────────────

        /// <summary>A yes / cancel page in the mapping pages' stack (Settings or the in-game menu).</summary>
        private void ConfirmMapping(string question, string yes, Action action)
        {
            var panel = NewMappingPage(question);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = yes, Glyph = "", Invoke = () => { panel.Back?.Invoke(); action(); } },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => panel.Back?.Invoke() },
            }, 1);
            PushMappingPage(panel, L10n.Get("Confirm"), question);
        }

        /// <summary>
        /// Set a page's rows again after a change. When the rows are the same ones (by label) only their values are
        /// re-read, so a stepper being changed keeps going; when rows came or went (a paddle got the role), the list is
        /// rebuilt with the focus on the same row, else on <paramref name="fallback"/>.
        /// </summary>
        private static void SetRowsKeepingFocus(PadPanel panel, List<string> shape, List<PadRow> rows, string? fallback)
        {
            var labels = rows.Select(row => (row.Header ? "#" : "") + row.Label).ToList();
            if (labels.SequenceEqual(shape))
            {
                panel.List.RefreshValues();
                return;
            }
            string? focused = panel.List.Current?.Label;
            int index = focused == null ? -1 : rows.FindIndex(row => !row.Header && row.Label == focused);
            if (index < 0 && focused != null && fallback != null) index = rows.FindIndex(row => !row.Header && row.Label == fallback);
            shape.Clear();
            shape.AddRange(labels);
            panel.List.SetRows(rows, Math.Max(0, index));
        }

        /// <summary>
        /// Run <paramref name="build"/> when the mapping changes while <paramref name="element"/> is shown, and when it is
        /// shown again (Settings takes hidden pages out of the tree, so they miss changes meanwhile).
        /// </summary>
        private static void RebuildOnChange(FrameworkElement element, Action build)
        {
            void Changed()
            {
                if (element.DispatcherQueue.HasThreadAccess) build();
                else element.DispatcherQueue.TryEnqueue(() => build());
            }
            element.Loaded += (_, _) =>
            {
                ControllerMap.Changed -= Changed;
                ControllerMap.Changed += Changed;
                build();
            };
            element.Unloaded += (_, _) => ControllerMap.Changed -= Changed;
        }

        /// <summary>In the in-game menu (no preview pane): the focused row's picture beside the list.</summary>
        private void AddMenuPreview(PadPanel panel, Func<UIElement?> preview)
        {
            if (!_host.GameMenuOpen) return;
            var host = new ContentControl { VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            panel.SetListPreview(host);
            void Update() => host.Content = preview();
            panel.List.Updated += Update;
            Update();
        }
    }
}
