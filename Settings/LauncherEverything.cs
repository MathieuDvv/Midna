using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Midna.Settings;

internal static class LauncherEverything
{
    private static readonly object Gate = new();
    private static Sdk? sdk;
    private static long nextProbe;

    internal static List<LauncherResult>? Search(string query, CancellationToken token)
    {
        if (query.IndexOfAny(['"', '|', '<', '>', '*', '?', ':', '\\', '/']) >= 0) return null;
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            if (sdk is null && Environment.TickCount64 >= nextProbe)
            {
                nextProbe = Environment.TickCount64 + 15_000;
                sdk = Load();
            }
            if (sdk is not { } api) return null;
            api.Reset();
            try
            {
                api.SetSearch(string.Join(" ", LauncherSearch.Words(query).Select(word => "\"" + word + "\"")));
                api.SetMax(LauncherSearch.FileLimit);
                api.SetSort(14); // Most recently modified first.
                api.SetRequestFlags(4); // Full path and file name.
                if (!api.Query(true)) return null;
                var results = new List<LauncherResult>();
                var buffer = new StringBuilder(32768);
                uint count = api.Count();
                for (uint index = 0; index < count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    buffer.Clear();
                    if (api.Path(index, buffer, (uint)buffer.Capacity) == 0) continue;
                    string path = buffer.ToString();
                    if (File.Exists(path) || Directory.Exists(path)) results.Add(LauncherSearch.FromPath(path));
                }
                return results;
            }
            finally { api.Reset(); }
        }
    }

    private static Sdk? Load()
    {
        foreach (string directory in new[] { SearchConfiguration.DirectoryPath, Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles), "Everything"), Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles), "Everything 1.5a") })
        {
            string path = Path.Combine(directory, "Everything64.dll");
            if (!NativeLibrary.TryLoad(path, out nint library)) continue;
            try { return new(library); }
            catch (EntryPointNotFoundException) { NativeLibrary.Free(library); }
        }
        return null;
    }

    private sealed class Sdk(nint library)
    {
        internal readonly StringParameter SetSearch = Bind<StringParameter>(library, "Everything_SetSearchW");
        internal readonly UIntParameter SetMax = Bind<UIntParameter>(library, "Everything_SetMax");
        internal readonly UIntParameter SetSort = Bind<UIntParameter>(library, "Everything_SetSort");
        internal readonly UIntParameter SetRequestFlags = Bind<UIntParameter>(library, "Everything_SetRequestFlags");
        internal readonly QueryParameter Query = Bind<QueryParameter>(library, "Everything_QueryW");
        internal readonly CountResult Count = Bind<CountResult>(library, "Everything_GetNumResults");
        internal readonly PathResult Path = Bind<PathResult>(library, "Everything_GetResultFullPathNameW");
        internal readonly ResetState Reset = Bind<ResetState>(library, "Everything_Reset");
    }

    private static T Bind<T>(nint library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)] private delegate void StringParameter(string value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void UIntParameter(uint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate bool QueryParameter(bool wait);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint CountResult();
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)] private delegate uint PathResult(uint index, StringBuilder path, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ResetState();
}
