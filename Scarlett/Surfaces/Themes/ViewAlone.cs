namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// View pressed on its own and let go (docs/theme-packages.md, section 4): what opens the theme preview's dialog. Fed
    /// once per controller poll with whether View is down, whether any other button is, and whether the poll counts (the
    /// launcher reads the controller, not a game); it says yes once, at the poll View is let go, when no other button was
    /// down at any poll while View was. So View and ≡ together, the recovery panel's hold, never opens the dialog, in
    /// whichever order they go down or come up. A View already down when counting begins, or down while a poll didn't
    /// count, doesn't count either. Free of WinUI and of the clock, so the tests drive it.
    /// </summary>
    internal sealed class ViewAlone
    {
        private bool _down, _spoiled;

        /// <summary>Forgets the press: the reader stopped, so what happened meanwhile wasn't seen.</summary>
        public void Reset()
        {
            _down = false;
            _spoiled = false;
        }

        /// <param name="viewDown">View is down at this poll.</param>
        /// <param name="othersDown">Another button (≡, a face button, a direction, a trigger) is down at this poll.</param>
        /// <param name="counting">The poll counts: the launcher reads the controller in front, not over a game.</param>
        /// <returns>True at the one poll View is let go after being pressed alone.</returns>
        public bool Update(bool viewDown, bool othersDown, bool counting)
        {
            if (viewDown)
            {
                if (!_down)
                {
                    _down = true;
                    // Pressed while something else was held, or while not counting: not on its own.
                    _spoiled = othersDown || !counting;
                }
                else if (othersDown || !counting) _spoiled = true;
                return false;
            }
            if (!_down) return false;
            // Another button going down at the very poll View comes up isn't "alone" either: that press goes where it goes.
            bool alone = !_spoiled && counting && !othersDown;
            _down = false;
            _spoiled = false;
            return alone;
        }
    }
}
