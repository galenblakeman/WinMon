using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinMon.Ai;

internal sealed class AiCredentialChanges(string? openAi, string? claude)
{
    internal string? OpenAi { get; } = openAi;
    internal string? Claude { get; } = claude;
    internal string? Jan { get; init; }
    internal string? UnslothDesktop { get; init; }
    internal string? LlamaCpp { get; init; }

    internal IEnumerable<(AiProvider Provider, string Key)> Entries
    {
        get
        {
            if (OpenAi is not null) yield return (AiProvider.OpenAi, OpenAi);
            if (Claude is not null) yield return (AiProvider.Claude, Claude);
            if (Jan is not null) yield return (AiProvider.Jan, Jan);
            if (UnslothDesktop is not null) yield return (AiProvider.UnslothDesktop, UnslothDesktop);
            if (LlamaCpp is not null) yield return (AiProvider.LlamaCpp, LlamaCpp);
        }
    }
}

internal static class AiCredentials
{
    private const int Generic = 1;
    private const int LocalMachine = 2;
    private const int NotFound = 1168;
    internal const int MaximumKeyLength = 512;

    private static string Target(AiProvider provider, Guid id) => provider switch
    {
        AiProvider.OpenAi => $"WinMon/AskAI/OpenAI/{id:N}",
        AiProvider.Claude => $"WinMon/AskAI/Claude/{id:N}",
        AiProvider.Jan or AiProvider.UnslothDesktop or AiProvider.LlamaCpp => $"WinMon/AskAI/{provider}/{id:N}",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    internal static string? Read(AiPreferences preferences)
    {
        if (preferences.ActiveCredentialId is not { } id) return null;
        if (!CredRead(Target(preferences.Provider, id), Generic, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return HasKeyBlob(credential)
                ? Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / 2)
                : null;
        }
        finally { CredFree(pointer); }
    }

    internal static bool HasSavedKey(AiPreferences preferences)
    {
        if (preferences.ActiveCredentialId is not { } id ||
            !CredRead(Target(preferences.Provider, id), Generic, 0, out var pointer))
            return false;

        try { return HasKeyBlob(Marshal.PtrToStructure<Credential>(pointer)); }
        finally { CredFree(pointer); }
    }

    private static bool HasKeyBlob(Credential credential) =>
        credential.BlobSize is > 0 and <= MaximumKeyLength * 2 && credential.BlobSize % 2 == 0;

    internal static Guid? StageReplacement(AiProvider provider, string key)
    {
        if (key.Length == 0) return null;
        var id = Guid.NewGuid();
        Write(provider, id, key);
        return id;
    }

    private static void Write(AiProvider provider, Guid id, string key)
    {
        var target = Marshal.StringToCoTaskMemUni(Target(provider, id));
        var blob = IntPtr.Zero;
        try
        {
            blob = Marshal.StringToCoTaskMemUni(key);
            var credential = new Credential
            {
                Type = Generic, TargetName = target, Blob = blob,
                BlobSize = key.Length * sizeof(char), Persist = LocalMachine
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
            Marshal.FreeCoTaskMem(target);
        }
    }

    internal static void Delete(AiProvider provider, Guid? id)
    {
        if (id is not { } value || CredDelete(Target(provider, value), Generic, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error != NotFound)
            System.Diagnostics.Trace.TraceWarning("WinMon could not remove an Ask AI credential. Windows error {0}.", error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);
}
