using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Desktop controls in the Controller panel: the Desktop map's pages (the assign page for one of its buttons, a
    /// group's table, and "Pointer and sticks" below the picture), and the rows Settings → Desktop controls shows
    /// (<see cref="DesktopControlsSettingsRows"/>). The Desktop map is
    /// chosen in the map chooser like any other map (<see cref="ControllerMap.EditingDesktop"/>); what runs it is
    /// DesktopControlsService. Every change is a copy of the settings put in place by <see cref="ControllerMap.ChangeDesktop"/>.
    /// </summary>
    internal sealed partial class ControllerPages
    {
        /// <summary>The line under "Pointer and sticks": "Off", or "Pointer 50%  ·  Scroll 50%".</summary>
        internal static string DesktopControlsSummary()
        {
            var settings = ControllerMap.Desktop;
            return settings.Enabled
                ? L10n.Format("DesktopSpeedSummary", DesktopMap.Speed(settings.PointerSpeed), DesktopMap.Speed(settings.ScrollSpeed))
                : L10n.Get("Off");
        }

        /// <summary>"A · Desktop map": the title of a Desktop map button's pages.</summary>
        private static string DesktopAssignTitle(GamepadInputId id) => L10n.Format("DesktopButton0", DesktopMapNames.Button(id));

        // ── Assign page ─────────────────────────────────────────────────

        /// <summary>
        /// What one button does in the Desktop map: the default layout's function, nothing, a mouse function, a keyboard
        /// key or combination (the same key picker as the other maps), or a Windows action. There is no controller button
        /// to send and no secondary function here. A back paddle can also be given the Secondary-function role, as in the
        /// other maps: the role is the same everywhere, so it is ticked alone while the paddle has it, and any other pick
        /// takes it away again. The current choice is ticked; a pick applies and goes back.
        /// </summary>
        private void OpenDesktopAssignPage(GamepadInputId id)
        {
            // A back paddle without chip remapping: the device's own software decides what it sends.
            if (!ControllerMap.DesktopChangeable(id))
            {
                _host.ShowToast(L10n.Get("AssignThisButtonInYourDeviceControllerSoftware"));
                return;
            }
            string title = DesktopAssignTitle(id);
            var panel = NewMappingPage(title);
            Func<UIElement> preview = () => ControllerMapArt.Picture(new[] { id });

            var current = ControllerMap.GetDesktop(id);
            var kind = DesktopMap.KindOf(current);
            // A paddle set to Secondary function: only that row is ticked (its own function here waits for the role to go).
            bool role = ControllerMap.IsSecondaryPaddle(id);
            bool isDefault = !role && ControllerMap.DesktopIsDefault(id);
            // While the button does what the default layout says only the default row is ticked, even when that is
            // also one of the choices below (the right trigger's left click).
            bool Is(DesktopFunctionKind k) => !role && !isDefault && kind == k;

            void Pick(DesktopFunction? function)
            {
                // On a paddle this also takes the Secondary-function role away (ControllerMap.SetDesktop).
                if (!ControllerMap.SetDesktop(id, function)) DebugLogger.Log($"[Controller] desktop {id} can't be changed here");
                panel.Back?.Invoke();
            }

            PadRow Choice(string label, bool ticked, Action pick) => new()
            {
                Label = label,
                Value = () => ticked ? "✓" : "",
                Preview = preview,
                Invoke = pick,
            };

            var rows = new List<PadRow>
            {
                Choice(L10n.Format("FunctionDefault0", DesktopMapNames.Function(DesktopMap.Default(id))), isDefault, () => Pick(null)),
                Choice(L10n.Get("Nothing"), Is(DesktopFunctionKind.Nothing), () => Pick(DesktopMap.Nothing)),
            };
            // The paddle role is the Ally chip's (a Legion's back buttons take the role on their own page).
            if (ControllerMap.ChipRemapping && ControllerMap.GroupOf(id) == ButtonGroup.BackPaddles)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("SecondaryFunction"),
                    Detail = L10n.Get("SecondaryFunctionPaddleDescription"),
                    Value = () => role ? "✓" : "",
                    Preview = preview,
                    Invoke = () =>
                    {
                        ControllerMap.SetPaddleRole(id, true);
                        panel.Back?.Invoke();
                    },
                });
            rows.Add(PadRow.Section(L10n.Get("DesktopMouse")));
            foreach (var mouse in DesktopMap.MouseFunctions)
                rows.Add(Choice(DesktopMapNames.Mouse(mouse), Is(DesktopFunctionKind.Mouse) && current.Mouse == mouse,
                    () => Pick(DesktopMap.Mouse(mouse))));
            rows.Add(PadRow.Section(L10n.Get("DesktopKeyboard")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("KeyboardKeyOrCombination"), OpensPage = true,
                Value = () => Is(DesktopFunctionKind.Key) ? ControllerMap.KeyName(current.Key) + "  ✓" : "",
                Preview = preview,
                Invoke = () => OpenKeyPickerFor(id, MapSlot.Primary, panel),
            });
            rows.Add(PadRow.Section(L10n.Get("WindowsAction")));
            foreach (var action in ControllerMap.OfferedActions(DesktopMap.Actions))
                rows.Add(Choice(ControllerMap.ActionName(action), Is(DesktopFunctionKind.Action) && ControllerMap.DisplayedAction(current.Action) == action,
                    () => Pick(DesktopMap.Action(action))));

            int focus = Math.Max(0, rows.FindIndex(row => row.Value?.Invoke() is { } value && value.EndsWith("✓")));
            panel.List.SetRows(rows, focus);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, L10n.Get("DesktopMapDescription"));
        }

        /// <summary>
        /// A group (A B X Y, the D-pad) of the Desktop map, in the same table as the other maps: one cell per button (no
        /// secondary column), and Reset these buttons. A cell opens <see cref="OpenDesktopAssignPage"/> (through OpenAssignPage).
        /// </summary>
        private void BuildDesktopGroup(ControllerSlotTable table, ControllerMapEditor.Label label)
        {
            var slots = label.Buttons.Select(id => new ControllerSlotTable.SlotRow(id, DesktopMapNames.Button(id),
                ControllerMap.DesktopText(id), ControllerMap.DesktopIsChanged(id),
                ControllerMap.DesktopChangeable(id) ? null : L10n.Get("AssignThisButtonInYourDeviceControllerSoftware"),
                "", false, null)).ToList();
            var actions = new List<ControllerSlotTable.ActionRow>
            {
                new(L10n.Get("ResetTheseButtons"), "",
                    () => ConfirmMapping(L10n.Format("Reset0", label.Name), L10n.Get("Reset"), () => ResetButtons(label.Buttons))),
            };
            table.SetContent(slots, actions, null, false);
        }

        /// <summary>Clear this map, for the Desktop map: its buttons back to the default layout, the rest of desktop controls kept.</summary>
        private PadRow ClearDesktopMapRow() => new()
        {
            Label = L10n.Get("ClearThisMap"),
            Detail = L10n.Get("ClearDesktopMapDescription"),
            Value = () => L10n.Format("0Changed", ControllerMap.DesktopChangeCount()),
            Invoke = () => ConfirmMapping(L10n.Format("Clear0", L10n.Get("DesktopMap")), L10n.Get("Clear"), ControllerMap.ClearDesktopMap),
        };

        // ── Pointer and sticks ──────────────────────────────────────────

        /// <summary>Below the picture while the Desktop map is edited: the switch, speeds, sticks, View and Menu, and the app lists.</summary>
        private void OpenDesktopControls()
        {
            string title = L10n.Get("PointerAndSticks");
            var panel = NewMappingPage(title);
            var shape = new List<string>();
            // Rows come and go with the app lists; the focus stays on the row it was on, else on the switch.
            void Build() => SetRowsKeepingFocus(panel, shape, DesktopControlsRows(), L10n.Get("DesktopControls"));
            Build();
            RebuildOnChange(panel, Build);
            PushMappingPage(panel, title, L10n.Get("DesktopMapDescription"));
        }

        // ── Settings → Desktop controls ─────────────────────────────────

        /// <summary>"Edit the Desktop map": the controller picture on the Desktop map, as a page in Settings.</summary>
        private PadRow DesktopMapRow() => new()
        {
            Label = L10n.Get("DesktopEditMap"), OpensPage = true,
            PreviewDetail = L10n.Get("DesktopMapDescription"),
            Value = () => L10n.Format("0Changed", ControllerMap.DesktopChangeCount()),
            Invoke = () =>
            {
                ControllerMap.EditingDesktop = true;
                _settings.OpenPage(NewPicturePage(inSettings: true), L10n.Get("DesktopMap"), null, wide: true);
            },
        };

        /// <summary>
        /// The desktop controls rows: the switch, speeds, aim assist, sticks, View and Menu, the app lists and the reset.
        /// withMapRow: Settings → Desktop controls, which also leads to the Desktop map's picture (the page under the
        /// picture itself does not need the way back to it).
        /// </summary>
        internal List<PadRow> DesktopControlsRows(bool withMapRow = false)
        {
            static DesktopControlsSettings Desktop() => ControllerMap.Desktop;
            // Every change is made to a copy: the settings in use are read on another thread.
            static void Change(Action<DesktopControlsSettings> change) => ControllerMap.ChangeDesktop(current =>
            {
                var copy = current.Copy();
                change(copy);
                return copy;
            });
            static double Fraction(int percent) =>
                Array.IndexOf(DesktopMap.SpeedSteps, DesktopMap.Speed(percent)) / (double)(DesktopMap.SpeedSteps.Length - 1);
            var stickNames = DesktopMap.StickModes.Select(DesktopMapNames.StickMode).ToList();

            var rows = new List<PadRow>
            {
                new()
                {
                    Label = L10n.Get("DesktopControls"),
                    Detail = L10n.Get("DesktopControlsDetail"),
                    IsOn = () => Desktop().Enabled,
                    Adjust = _ => Change(s => s.Enabled = !s.Enabled),
                    // As on the gyro aiming page: another app holding the controller keeps Scarlett from reading it.
                    Note = () => GyroAimService.ControllerHolder is { } holder ? L10n.Format("GyroOffWhile0HasController", holder) : null,
                },
                new()
                {
                    Label = L10n.Get("DesktopPointerSpeed"), Indent = true, Stepper = true,
                    Value = () => L10n.Format("GyroPercent0", DesktopMap.Speed(Desktop().PointerSpeed)),
                    Fraction = () => Fraction(Desktop().PointerSpeed),
                    Adjust = step => Change(s => s.PointerSpeed = DesktopMap.StepSpeed(s.PointerSpeed, step)),
                },
                new()
                {
                    Label = L10n.Get("DesktopScrollSpeed"), Indent = true, Stepper = true,
                    Value = () => L10n.Format("GyroPercent0", DesktopMap.Speed(Desktop().ScrollSpeed)),
                    Fraction = () => Fraction(Desktop().ScrollSpeed),
                    Adjust = step => Change(s => s.ScrollSpeed = DesktopMap.StepSpeed(s.ScrollSpeed, step)),
                },
                new()
                {
                    Label = L10n.Get("DesktopAimAssist"), Indent = true, Stepper = true,
                    Detail = L10n.Get("DesktopAimAssistDetail"),
                    Value = () => DesktopMap.AimStrength(Desktop()) is var strength && strength > 0
                        ? L10n.Format("GyroPercent0", strength) : L10n.Get("Off"),
                    Fraction = () => Array.IndexOf(DesktopMap.AimSteps, DesktopMap.AimStrength(Desktop())) / (double)(DesktopMap.AimSteps.Length - 1),
                    Adjust = step => Change(s => s.AimAssistStrength = DesktopMap.StepAim(DesktopMap.AimStrength(s), step)),
                },
            };
            // The outline only means something while aim assist is on; the row comes and goes with it.
            if (DesktopMap.AimStrength(Desktop()) > 0)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("DesktopAimAssistOutline"), Indent = true,
                    IsOn = () => Desktop().AimAssistOutline,
                    Adjust = _ => Change(s => s.AimAssistOutline = !s.AimAssistOutline),
                });
            rows.AddRange(new[]
            {
                new PadRow
                {
                    Label = L10n.Get("DesktopLeftStick"), Indent = true,
                    Options = stickNames,
                    Selected = () => Array.IndexOf(DesktopMap.StickModes, DesktopMap.StickMode(Desktop(), left: true)),
                    Choose = index => Change(s => s.LeftStick = DesktopMap.StickModes[index]),
                },
                new PadRow
                {
                    Label = L10n.Get("DesktopRightStick"), Indent = true,
                    Options = stickNames,
                    Selected = () => Array.IndexOf(DesktopMap.StickModes, DesktopMap.StickMode(Desktop(), left: false)),
                    Choose = index => Change(s => s.RightStick = DesktopMap.StickModes[index]),
                },
                // View and Menu have no label on the picture (the drawings don't show them): their rows are here.
                PadRow.Section(L10n.Get("DesktopViewAndMenu")),
                DesktopButtonRow(GamepadInputId.View),
                DesktopButtonRow(GamepadInputId.Menu),
                PadRow.Section(L10n.Get("DesktopOffApps")),
            });

            // A settings file may hold no list at all (Copy makes it an empty one).
            var offApps = Desktop().OffApps ?? new List<string>();
            var onApps = Desktop().OnApps ?? new List<string>();
            var onGames = Desktop().OnGames ?? new List<string>();
            if (offApps.Count == 0)
                rows.Add(new PadRow { Label = L10n.Get("NoneYet"), Enabled = false, Note = () => L10n.Get("DesktopOffAppsEmpty") });
            foreach (var app in offApps) rows.Add(AppRow(app, off: true));
            // Only once something is on the list: turning desktop controls on in an app is done from the layout card,
            // in a game from its options too. Games show by name; one no longer in the library by its key.
            if (onApps.Count > 0 || onGames.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Get("DesktopOnApps")));
                foreach (var app in onApps) rows.Add(AppRow(app, off: false));
                foreach (var key in onGames) rows.Add(GameRow(key));
            }

            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(ClearDesktopMapRow());
            // In Settings: the way to the Desktop map's picture, just before View and Menu (the rest of the map).
            if (withMapRow)
            {
                string viewAndMenu = L10n.Get("DesktopViewAndMenu");
                int at = rows.FindIndex(row => row.Header && row.Label == viewAndMenu);
                rows.InsertRange(at < 0 ? rows.Count : at, new[] { PadRow.Section(L10n.Get("DesktopMap")), DesktopMapRow() });
            }
            return rows;

            // A removes the app from its list (after a yes), so the rules decide for it again.
            PadRow AppRow(string app, bool off) => new()
            {
                Label = app,
                PreviewDetail = L10n.Get(off ? "DesktopOffAppDetail" : "DesktopOnAppDetail"),
                Value = () => L10n.Get("Remove"),
                Invoke = () => ConfirmMapping(L10n.Format("Remove0", app), L10n.Get("Remove"), () => Change(s =>
                {
                    s.OffApps.RemoveAll(a => a == app);
                    s.OnApps.RemoveAll(a => a == app);
                })),
            };

            // A game turned on by hand: A takes it off the list (after a yes), so it uses its own controls again.
            PadRow GameRow(string key)
            {
                string name = LibraryService.Games.FirstOrDefault(game => game.Key == key)?.Name ?? key;
                return new()
                {
                    Label = name,
                    PreviewDetail = L10n.Get("DesktopOnGameDetail"),
                    Value = () => L10n.Get("Remove"),
                    Invoke = () => ConfirmMapping(L10n.Format("Remove0", name), L10n.Get("Remove"), () => Change(s => s.OnGames.RemoveAll(k => k == key))),
                };
            }
        }

        /// <summary>
        /// Desktop controls in a game instead of its own controls, as a switch: in the game's options (≡) and below its
        /// map's picture in Settings → Controller. Kept by the game's key (DesktopControlsSettings.OnGames).
        /// </summary>
        internal static PadRow DesktopInGameRow(Game game) => new()
        {
            Label = L10n.Get("DesktopInGame"),
            Detail = L10n.Get("DesktopInGameDetail"),
            Glyph = "\uE962",
            IsOn = () => ControllerMap.DesktopInGame(game),
            Adjust = _ => ControllerMap.SetDesktopInGame(game, !ControllerMap.DesktopInGame(game)),
        };

        /// <summary>A Desktop map button as a row (View and Menu): its function, and A for its assign page.</summary>
        private PadRow DesktopButtonRow(GamepadInputId id) => new()
        {
            Label = DesktopMapNames.Button(id), OpensPage = true,
            Value = () => DesktopMapNames.Function(ControllerMap.GetDesktop(id)),
            Invoke = () => OpenDesktopAssignPage(id),
        };
    }
}
