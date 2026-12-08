using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OtimizaPC.Core.Updates
{
    internal static class InstallerSignature
    {
        private static readonly Version LastUnsignedRelease = new Version(1, 6, 0, 0);
        private static readonly string PublisherFingerprint = typeof(InstallerSignature).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "NutriOtimizaPublisherSha256")?.Value;

        internal static void Validate(FileStream stream, Version version)
        {
            if (version <= LastUnsignedRelease) return;
            if (string.IsNullOrEmpty(PublisherFingerprint))
                throw new InvalidOperationException("Esta versão do aplicativo não tem o certificado do publicador configurado para verificar a atualização.");

            Verify(stream, PublisherFingerprint);
        }

        internal static void Verify(FileStream stream, string expectedFingerprint)
        {
            // WINTRUST_ACTION_GENERIC_VERIFY_V2: política Authenticode do Windows.
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            stream.Position = 0;
            var handle = stream.SafeFileHandle;
            var file = new WinTrustFile
            {
                Size = (uint)Marshal.SizeOf<WinTrustFile>(),
                Path = stream.Name,
                Handle = handle.DangerousGetHandle(),
            };
            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2, // WTD_UI_NONE
                Choice = 1, // WTD_CHOICE_FILE
                StateAction = 1, // WTD_STATEACTION_VERIFY
                ProviderFlags = 0x80, // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };

            data.File = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFile>());
            Marshal.StructureToPtr(file, data.File, false);
            try
            {
                var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                if (result != 0)
                    throw new InvalidOperationException($"A assinatura do instalador não é válida (0x{result:X8}).");

                var provider = WTHelperProvDataFromStateData(data.State);
                var signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                var certificate = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
                if (certificate == IntPtr.Zero)
                    throw new InvalidOperationException("O Windows não identificou o publicador do instalador.");

                var context = Marshal.PtrToStructure<ProviderCertificate>(certificate).Context;
                if (context == IntPtr.Zero)
                    throw new InvalidOperationException("O Windows não retornou o certificado do instalador.");

                using (var identity = new X509Certificate2(context))
                using (var sha = SHA256.Create())
                {
                    var fingerprint = BitConverter.ToString(sha.ComputeHash(identity.RawData)).Replace("-", string.Empty);
                    if (!string.Equals(fingerprint, expectedFingerprint, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("O instalador não foi assinado pelo publicador esperado.");
                }
            }
            finally
            {
                if (data.State != IntPtr.Zero)
                {
                    data.StateAction = 2; // WTD_STATEACTION_CLOSE
                    WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                }
                Marshal.DestroyStructure<WinTrustFile>(data.File);
                Marshal.FreeHGlobal(data.File);
                GC.KeepAlive(handle);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFile
        {
            public uint Size;
            public string Path;
            public IntPtr Handle;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustData
        {
            public uint Size;
            public IntPtr Policy;
            public IntPtr Sip;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint Choice;
            public IntPtr File;
            public uint StateAction;
            public IntPtr State;
            public IntPtr Url;
            public uint ProviderFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

        // Campos iniciais de CRYPT_PROVIDER_CERT.
        [StructLayout(LayoutKind.Sequential)]
        private struct ProviderCertificate
        {
            public uint Size;
            public IntPtr Context;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref WinTrustData data);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer, bool counterSigner, uint counterSignerIndex);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificate);
    }
}
