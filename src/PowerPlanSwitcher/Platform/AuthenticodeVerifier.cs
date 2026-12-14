using System.Runtime.InteropServices;

namespace PowerPlanSwitcher.Platform;

/// <summary>What WinVerifyTrust says about a file's Authenticode signature.</summary>
public enum SignatureStatus
{
    /// <summary>Signature present and trusted.</summary>
    Valid,

    /// <summary>No (usable) signature found. Current releases are unsigned.</summary>
    Unsigned,

    /// <summary>Signature present but invalid or untrusted (e.g. tampered file).</summary>
    Invalid,

    /// <summary>The verification API itself was unavailable.</summary>
    Unavailable,
}

/// <summary>
/// Thin wrapper over wintrust.dll WinVerifyTrust. Never throws. Only a small set
/// of "signature present but bad" result codes map to <see cref="SignatureStatus.Invalid"/>;
/// everything else that is not a clean pass (provider unknown, no signature) is
/// treated as unsigned so unsigned releases keep installing.
/// </summary>
public static class AuthenticodeVerifier
{
    // WINTRUST_ACTION_GENERIC_VERIFY_V2
    private static readonly Guid GenericVerifyV2 = new("00aac56b-cd44-11d0-8cc2-00c04f5096e0");

    private const uint WtdUiNone = 1;
    private const uint WtdRevocationNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 0;

    // TRUST_E_BAD_DIGEST: signature exists but the file does not match it.
    private const uint TrustEBadDigest = 0x80096010;
    // No signature at all (TRUST_E_NOSIGNATURE), or no usable provider/subject form.
    private const uint TrustENoSignature = 0x800B0100;
    private const uint TrustEProviderUnknown = 0x800B0001;
    private const uint TrustESubjectFormUnknown = 0x800B0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint CbStruct;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint CbStruct;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo; // WINTRUST_FILE_INFO* when UnionChoice == WtdChoiceFile
        public uint StateAction;
        public IntPtr WvtStateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern uint WinVerifyTrust(
        IntPtr hwnd,
        [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionId,
        ref WinTrustData pWVTData);

    public static SignatureStatus Check(string path)
    {
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                CbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = path,
                FileHandle = IntPtr.Zero,
                KnownSubject = IntPtr.Zero,
            };

            var data = new WinTrustData
            {
                CbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevocationNone,
                UnionChoice = WtdChoiceFile,
                StateAction = WtdStateActionVerify,
            };

            IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
                data.FileInfo = fileInfoPtr;

                uint result = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data);
                return MapResult(result);
            }
            finally
            {
                // Releases the unmanaged copy of the marshaled LPWStr path first.
                try
                {
                    Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPtr);
                }
                catch (Exception)
                {
                }

                Marshal.FreeHGlobal(fileInfoPtr);
            }
        }
        catch (DllNotFoundException)
        {
            return SignatureStatus.Unavailable;
        }
        catch (EntryPointNotFoundException)
        {
            return SignatureStatus.Unavailable;
        }
        catch (Exception)
        {
            return SignatureStatus.Unavailable;
        }
    }

    /// <summary>
    /// Maps a raw WinVerifyTrust result. "No signature" codes map to Unsigned
    /// (current releases are unsigned and must keep installing), any
    /// signature-present-but-untrusted code maps to Invalid, and anything
    /// unrecognised maps to Unavailable (proceed with a warning) so an odd
    /// environment result never masquerades as a trusted or bad signature.
    /// </summary>
    public static SignatureStatus MapResult(uint result)
    {
        if (result == 0)
        {
            return SignatureStatus.Valid;
        }

        if (result is TrustENoSignature or TrustEProviderUnknown or TrustESubjectFormUnknown)
        {
            return SignatureStatus.Unsigned;
        }

        // TRUST_E_BAD_DIGEST and the CERT_E_* family (0x800B01xx: expired,
        // chaining, untrusted root/CA, revoked, wrong usage, explicit
        // distributor, …) all mean a signature is present but not trusted.
        if (result == TrustEBadDigest || (result & 0xFFFFFF00) == 0x800B0100)
        {
            return SignatureStatus.Invalid;
        }

        return SignatureStatus.Unavailable;
    }
}
