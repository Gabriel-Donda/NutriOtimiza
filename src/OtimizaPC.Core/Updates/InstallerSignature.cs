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
        // CERT_E_UNTRUSTEDROOT: cadeia termina numa raiz que o Windows não confia (ex.: certificado autoassinado).
        internal const int CertUntrustedRoot = unchecked((int)0x800B0109);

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
                // Só vale a pena ler o certificado quando o resultado ainda pode ser aceito.
                // Com WTD_STATEACTION_VERIFY o State fica preenchido também em CERT_E_UNTRUSTEDROOT,
                // então o signatário pode ser lido antes da decisão; o finally sempre fecha o State.
                var canAccept = result == 0 || result == CertUntrustedRoot;
                if (!canAccept)
                    throw new InvalidOperationException($"A assinatura do instalador não é válida (0x{result:X8}).");

                var publisherMatches = SignerMatches(data.State, expectedFingerprint);
                if (!IsAcceptedTrustResult(result, publisherMatches))
                    throw new InvalidOperationException("O instalador não foi assinado pelo publicador esperado.");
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

        // Decide se o resultado do WinVerifyTrust é aceito, dado que o signatário confere (ou não) com o pin.
        // O publicador usa certificado autoassinado, que nas máquinas dos usuários resulta em
        // CERT_E_UNTRUSTEDROOT. Nesse caso o pin do SHA-256 do certificado embutido no build substitui
        // a cadeia de confiança: só aceitamos se o signatário for exatamente o certificado esperado.
        // O Windows já validou o digest (integridade do arquivo) antes de avaliar a cadeia, por isso
        // erros como TRUST_E_BAD_DIGEST, TRUST_E_NOSIGNATURE, CERT_E_EXPIRED e CERT_E_REVOKED
        // continuam sendo recusados mesmo com o pin.
        internal static bool IsAcceptedTrustResult(int result, bool publisherMatches)
        {
            if (!publisherMatches) return false;
            return result == 0 || result == CertUntrustedRoot;
        }

        private static bool SignerMatches(IntPtr state, string expectedFingerprint)
        {
            var provider = state == IntPtr.Zero ? IntPtr.Zero : WTHelperProvDataFromStateData(state);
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
                return !string.IsNullOrEmpty(expectedFingerprint)
                    && string.Equals(fingerprint, expectedFingerprint, StringComparison.OrdinalIgnoreCase);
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
