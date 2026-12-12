using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services
{
    /// <summary>
    /// Presses Play on a game's page in the Xbox app. Some setups (seen on an Xbox Ally X with the newer Xbox app) don't
    /// start an Xbox game launched the Start-menu way: Xbox opens the game's page in the Xbox app instead, behind the
    /// loading screen. The page's own Play button does start it, so Scarlett presses it through UI Automation, the
    /// interface screen readers use. Only on the page of the game being launched, and only a Play button.
    /// </summary>
    internal static class XboxAppPlay
    {
        public enum Result { Pressed, NotThatGame, NoButton, Failed }

        /// <summary>
        /// Play in the languages the Xbox app may be in. The button is also recognised by its automation id, which doesn't
        /// change with the language; the label is the fallback.
        /// </summary>
        private static readonly HashSet<string> PlayLabels = new(StringComparer.OrdinalIgnoreCase)
        {
            "Play", "Jugar", "Jogar", "Gioca", "Main", "Mainkan", "开始游戏", "玩", "玩游戏", "畅玩", "Jouer", "Spielen", "Spelen", "Graj", "Играть",
            "プレイ", "플레이", "Oyna", "Spela", "Spill", "Spil", "Pelaa", "Hrát",
        };

        /// <summary>Find the game's page in the Xbox app's window and press its Play button.</summary>
        /// <param name="detail">What was found, for the log (button names when none was pressed).</param>
        /// <param name="dryRun">Find the button but don't press it (a check against a real page).</param>
        public static Result TryPress(IntPtr xboxAppWindow, IReadOnlyList<string> gameNames, out string detail, bool dryRun = false)
        {
            detail = "";
            IUIAutomation? automation = null;
            IUIAutomationCondition? all = null;
            IUIAutomationCacheRequest? cache = null;
            var held = new List<object>();
            try
            {
                automation = CreateAutomation();
                if (automation == null) { detail = "UI Automation unavailable"; return Result.Failed; }
                if (automation.CreateTrueCondition(out all) < 0 || all == null) { detail = "no condition"; return Result.Failed; }
                // One trip to the Xbox app for the whole page: every property needed comes back with the elements.
                if (automation.CreateCacheRequest(out cache) < 0 || cache == null) { detail = "no cache request"; return Result.Failed; }
                foreach (var property in CachedProperties) cache.AddProperty(property);

                int count = 0;
                var titles = new List<double[]>();
                var buttons = new List<(IUIAutomationElement Element, string Name, string Id, double[] Rect)>();
                var wanted = gameNames.Select(Simple).Where(n => n.Length >= 3).Distinct().ToList();
                foreach (var target in PageWindows(xboxAppWindow))
                {
                    if (automation.ElementFromHandle(target, out var root) < 0 || root == null) continue;
                    held.Add(root);
                    if (root.FindAllBuildCache(4 /* TreeScope_Descendants */, all, cache, out var found) < 0 || found == null) continue;
                    held.Add(found);
                    found.get_Length(out int length);
                    count += length;
                    for (int i = 0; i < length; i++)
                    {
                        if (found.GetElement(i, out var element) < 0 || element == null) continue;
                        held.Add(element);
                        string name = Text(element, NameProperty);
                        int type = Number(element, ControlTypeProperty);
                        if (Flag(element, IsOffscreenProperty)) continue;
                        // The game's title on its page (a text, "Brotato" above Play on Xbox app 2701's page).
                        if (type is TextType or HeaderType && wanted.Contains(Simple(name)) && Rect(element) is { } title) titles.Add(title);
                        if (type != ButtonType && type != SplitButtonType) continue;
                        if (!Flag(element, IsEnabledProperty) || Rect(element) is not { } rect) continue;
                        buttons.Add((element, name, Text(element, AutomationIdProperty), rect));
                    }
                }
                if (count == 0) { detail = "the page shows nothing yet"; return Result.NoButton; }

                // A Play button: by automation id (any language), else by its label (Xbox app 2701 gives it no id).
                var plays = buttons.Where(b => IsPlayId(b.Id)).ToList();
                if (plays.Count == 0) plays = buttons.Where(b => PlayLabels.Contains(b.Name.Trim())).ToList();
                if (plays.Count == 0)
                {
                    detail = $"{count} elements, buttons: " + string.Join(", ", buttons.Take(24).Select(b => $"\"{b.Name}\"#{b.Id}"));
                    return Result.NoButton;
                }
                // The one that belongs to this game: the nearest below the game's title. Any other page (Home, with a Play
                // for another game and this one's name on a tile) has no such title over a Play.
                var play = plays.SelectMany(b => titles.Where(t => b.Rect[1] >= t[1] + t[3] - 1 && b.Rect[1] - t[1] < 8 * t[3] + 400
                                                                   && b.Rect[0] < t[0] + t[2] && t[0] < b.Rect[0] + b.Rect[2])
                                                         .Select(t => (Button: b, Gap: b.Rect[1] - t[1])))
                                .OrderBy(x => x.Gap).Select(x => x.Button).FirstOrDefault();
                if (play.Element == null)
                {
                    detail = $"Play found ({plays.Count}) but not under a title naming {string.Join(" / ", gameNames)} ({titles.Count} titles)";
                    return Result.NotThatGame;
                }

                if (dryRun) { detail = $"would press \"{play.Name}\"#{play.Id} at {play.Rect[0]:0},{play.Rect[1]:0} ({count} elements)"; return Result.Pressed; }
                if (play.Element.GetCurrentPattern(InvokePatternId, out var pattern) < 0 || pattern is not IUIAutomationInvokePattern invoke)
                {
                    detail = $"\"{play.Name}\"#{play.Id} can't be pressed";
                    Release(pattern);
                    return Result.Failed;
                }
                int hr = invoke.Invoke();
                Release(invoke);
                detail = $"\"{play.Name}\"#{play.Id}";
                return hr >= 0 ? Result.Pressed : Result.Failed;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return Result.Failed;
            }
            finally
            {
                for (int i = held.Count - 1; i >= 0; i--) Release(held[i]);
                Release(cache);
                Release(all);
                Release(automation);
            }
        }

        /// <summary>
        /// Where the page can be read. The Xbox app (2701, XboxPcAppCE) is a web page in WebView2: its own window shows no
        /// elements to UI Automation, the page is behind the render window inside it. Chromium builds that tree only once
        /// something asks, so the first read can come back empty; the caller tries again. The window itself comes last, for
        /// an Xbox app that draws its own controls.
        /// </summary>
        private static List<IntPtr> PageWindows(IntPtr window)
        {
            var found = new List<IntPtr>();
            EnumChildWindows(window, (child, _) =>
            {
                var name = new StringBuilder(64);
                GetClassName(child, name, name.Capacity);
                if (name.ToString() == "Chrome_RenderWidgetHostHWND" && IsWindowVisible(child)) found.Add(child);
                return true;
            }, IntPtr.Zero);
            found.Add(window);
            return found;
        }

        private static bool IsPlayId(string id) =>
            id.Length > 0 && id.Contains("play", StringComparison.OrdinalIgnoreCase)
            && !id.Contains("player", StringComparison.OrdinalIgnoreCase) && !id.Contains("playtime", StringComparison.OrdinalIgnoreCase)
            && !id.Contains("display", StringComparison.OrdinalIgnoreCase) && !id.Contains("playlist", StringComparison.OrdinalIgnoreCase);

        /// <summary>Letters and digits only, lower case: "Minecraft® for Windows" and "Minecraft for Windows" are the same.</summary>
        private static string Simple(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        private static string Text(IUIAutomationElement element, int property) =>
            element.GetCachedPropertyValue(property, out var value) >= 0 && value is string s ? s : "";

        private static int Number(IUIAutomationElement element, int property) =>
            element.GetCachedPropertyValue(property, out var value) >= 0 && value is int n ? n : 0;

        private static bool Flag(IUIAutomationElement element, int property) =>
            element.GetCachedPropertyValue(property, out var value) >= 0 && value is bool b && b;

        /// <summary>Left, top, width, height on screen; null when it has no size.</summary>
        private static double[]? Rect(IUIAutomationElement element) =>
            element.GetCachedPropertyValue(BoundingRectangleProperty, out var value) >= 0 && value is double[] { Length: 4 } r && r[2] > 0 && r[3] > 0 ? r : null;

        private static IUIAutomation? CreateAutomation()
        {
            foreach (var clsid in new[] { CUIAutomation8, CUIAutomation })
            {
                object? created = null;
                try
                {
                    var type = Type.GetTypeFromCLSID(clsid);
                    created = type != null ? Activator.CreateInstance(type) : null;
                    if (created is IUIAutomation automation) return automation;
                }
                catch { }
                Release(created);
            }
            return null;
        }

        private static void Release(object? com)
        {
            try { if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); }
            catch { }
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);

        // ------------------------------------------------------------------ UI Automation

        private static readonly Guid CUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");
        private static readonly Guid CUIAutomation8 = new("e22ad333-b25f-460c-83d0-0581107395c9");

        // Property, pattern and control type ids (UIAutomationClient.h).
        private const int BoundingRectangleProperty = 30001, ControlTypeProperty = 30003, NameProperty = 30005, IsEnabledProperty = 30010,
            AutomationIdProperty = 30011, IsOffscreenProperty = 30022;
        private static readonly int[] CachedProperties =
            { BoundingRectangleProperty, ControlTypeProperty, NameProperty, IsEnabledProperty, AutomationIdProperty, IsOffscreenProperty };
        private const int InvokePatternId = 10000;
        private const int ButtonType = 50000, HyperlinkType = 50005, ImageType = 50006, TextType = 50020, GroupType = 50026,
            SplitButtonType = 50031, PaneType = 50033, HeaderType = 50034;

        // Every interface lists its slots in UIAutomationClient.h's order up to the last one called. The slots not called
        // are placeholders that only keep the order (they are never called, so their signatures do not matter).

        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomation
        {
            void CompareElements();
            void CompareRuntimeIds();
            void GetRootElement();
            [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement? element);
            void ElementFromPoint();
            void GetFocusedElement();
            void GetRootElementBuildCache();
            void ElementFromHandleBuildCache();
            void ElementFromPointBuildCache();
            void GetFocusedElementBuildCache();
            void CreateTreeWalker();
            void get_ControlViewWalker();
            void get_ContentViewWalker();
            void get_RawViewWalker();
            void get_RawViewCondition();
            void get_ControlViewCondition();
            void get_ContentViewCondition();
            [PreserveSig] int CreateCacheRequest(out IUIAutomationCacheRequest? cacheRequest);
            [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition? condition);
        }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElement
        {
            void SetFocus();
            void GetRuntimeId();
            void FindFirst();
            void FindAll();
            void FindFirstBuildCache();
            [PreserveSig] int FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cacheRequest, out IUIAutomationElementArray? found);
            void BuildUpdatedCache();
            void GetCurrentPropertyValue();
            void GetCurrentPropertyValueEx();
            [PreserveSig] int GetCachedPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object? value);
            void GetCachedPropertyValueEx();
            void GetCurrentPatternAs();
            void GetCachedPatternAs();
            [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? pattern);
        }

        [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElementArray
        {
            [PreserveSig] int get_Length(out int length);
            [PreserveSig] int GetElement(int index, out IUIAutomationElement? element);
        }

        [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationCacheRequest
        {
            [PreserveSig] int AddProperty(int propertyId);
        }

        [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationCondition { }

        [ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationInvokePattern
        {
            [PreserveSig] int Invoke();
        }
    }
}
