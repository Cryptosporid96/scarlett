using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Scarlett.Services.Drivers
{
    /// <summary>
    /// The app's own check of a downloaded installer's signature, before it asks for administrator approval: the file's
    /// Authenticode signature must be valid (WinVerifyTrust) and its signer's organisation one the source allows
    /// (<see cref="DriverScripts.SignerAllowed"/>). The elevated script checks again on its own copy.
    /// </summary>
    internal static class Authenticode
    {
        /// <summary>The signer's certificate subject when the signature is valid; null when it isn't (or there is none).</summary>
        internal static string? ValidSigner(string path)
        {
            if (!Verify(path)) return null;
            try
            {
#pragma warning disable SYSLIB0057 // the signer of a signed file; there is no replacement API for this
                using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
                return cert.Subject;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] signer of {System.IO.Path.GetFileName(path)}: {ex.GetType().Name}");
                return null;
            }
        }

        private static bool Verify(string path)
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
            IntPtr filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(file, filePtr, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2,          // WTD_UI_NONE
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                    dwUnionChoice = 1,       // WTD_CHOICE_FILE
                    pFile = filePtr,
                    dwStateAction = 0,
                    dwProvFlags = 0x80,      // WTD_CACHE_ONLY_URL_RETRIEVAL: no network
                };
                int result = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data);
                if (result != 0) DebugLogger.Log($"[Drivers] {System.IO.Path.GetFileName(path)}: signature not valid (0x{result:X8})");
                return result == 0;
            }
            finally
            {
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(filePtr);
                Marshal.FreeHGlobal(filePtr);
            }
        }

        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);
    }
}
