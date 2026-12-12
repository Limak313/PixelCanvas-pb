using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PixelCanvas;

/// <summary>安装包 Authenticode 完整性校验、签名者固定（可选）与静默安装启动。</summary>
internal static class UpdateInstaller
{
    internal const string SignerThumbprintEnv = "PIXELCANVAS_UPDATE_SIGNER_THUMBPRINT";

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckNone = 0x00000080;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    private const int ErrorSuccess = 0;
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);
    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>
    /// 若配置了 PIXELCANVAS_UPDATE_SIGNER_THUMBPRINT，则通过 WinVerifyTrust 校验 PE 签名完整性并比对签名者指纹：
    /// 拒绝未签名、摘要篡改或指纹不符的安装包；显式固定指纹时允许签名摘要完整但根证书未受信任的自签名测试证书。
    /// </summary>
    internal static bool VerifySigner(string installerPath)
    {
        string? expected = Environment.GetEnvironmentVariable(SignerThumbprintEnv);
        if (string.IsNullOrWhiteSpace(expected)) return true;
        expected = NormalizeThumbprint(expected);
        if (expected.Length != 40) throw new UpdateException(UiText.InstallerThumbprintInvalid);

        int trustStatus = VerifyAuthenticode(installerPath);
        if (trustStatus == TrustENoSignature)
            throw new UpdateException(UiText.InstallerMissingSignature);
        if (trustStatus != ErrorSuccess && trustStatus != CertEUntrustedRoot)
            throw new UpdateException(UiText.InstallerSignatureIntegrityFailed(trustStatus));

        string actual;
        try { actual = GetSignerThumbprint(installerPath); }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UiText.InstallerMissingSignature, ex);
        }
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException(UiText.InstallerSignerMismatch);
        return true;
    }

    internal static int VerifyAuthenticode(string filePath)
    {
        IntPtr filePathPtr = IntPtr.Zero;
        IntPtr fileInfoPtr = IntPtr.Zero;
        var data = new WinTrustData
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
            dwUIChoice = WtdUiNone,
            fdwRevocationChecks = WtdRevokeNone,
            dwUnionChoice = WtdChoiceFile,
            dwStateAction = WtdStateActionVerify,
            dwProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval,
        };
        try
        {
            filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = filePathPtr,
            };
            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            data.pFile = fileInfoPtr;

            Guid action = WinTrustActionGenericVerifyV2;
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data);
        }
        finally
        {
            if (data.hWVTStateData != IntPtr.Zero)
            {
                data.dwStateAction = WtdStateActionClose;
                Guid action = WinTrustActionGenericVerifyV2;
                WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            }
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
        }
    }

    internal static string GetSignerThumbprint(string installerPath)
    {
        // CreateFromSignedFile 是读取 Authenticode 内嵌证书的唯一内置入口；已前置 WinVerifyTrust 校验签名完整性。
#pragma warning disable SYSLIB0057
        using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(installerPath));
#pragma warning restore SYSLIB0057
        return NormalizeThumbprint(certificate.Thumbprint);
    }

    private static string NormalizeThumbprint(string value) =>
        new string(value.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

    internal static void LaunchInstaller(string installerPath)
    {
        var start = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(installerPath) ?? Path.GetTempPath(),
        };
        if (Process.Start(start) is null) throw new UpdateException(UiText.InstallerLaunchError);
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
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
}
