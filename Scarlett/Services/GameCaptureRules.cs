namespace Scarlett.Services
{
    /// <summary>The rule behind GameCapture.Available, apart from the registry so it is tested.</summary>
    internal static class GameCaptureRules
    {
        /// <summary>
        /// Captures are on unless the user's switch (<paramref name="appCapture"/>) or the PC's policy
        /// (<paramref name="policy"/>) is 0. Windows leaves both out until something sets them: missing is on.
        /// </summary>
        public static bool Available(int? appCapture, int? policy) => appCapture != 0 && policy != 0;
    }
}
