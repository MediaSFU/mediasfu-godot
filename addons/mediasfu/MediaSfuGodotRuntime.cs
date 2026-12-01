using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Godot;
using MediaSFU.Unity;

namespace MediaSFU.Godot
{
    /// <summary>
    /// The engine glue the Unity SDK gets from Unity for free: where its log goes, where the native bridge loads from,
    /// and a way back to the main thread for client events (which fire on socket and thread-pool threads).
    /// <see cref="MediaSfuRoom"/> calls <see cref="Install"/> and <see cref="Drain"/> for you.
    /// </summary>
    public static class MediaSfuGodotRuntime
    {
        public const string NativeLibraryName = "MediaSFUNativeBridge";

        private static readonly ConcurrentQueue<Action> MainThreadWork = new ConcurrentQueue<Action>();
        private static readonly object InstallLock = new object();
        private static bool _installed;
        private static int _mainThreadId = -1;

        /// <summary>Where the bridge was loaded from, for diagnostics. Empty until the first native call.</summary>
        public static string NativeLibraryPath { get; private set; } = string.Empty;

        /// <summary>The folders the resolver tried last, for diagnostics when the bridge was not found.</summary>
        public static IReadOnlyList<string> NativeLibrarySearchLog { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// When false (the default), SDK log lines that arrive through <c>Console</c> go to the Godot log only if
        /// <see cref="VerboseSdkLog"/> is on. Errors raised by the SDK always surface through the room's signals.
        /// </summary>
        public static bool VerboseSdkLog { get; set; }

        /// <summary>True when called on the thread that called <see cref="Install"/> (Godot's main thread).</summary>
        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        /// <summary>
        /// Call once, on the main thread, before the first MediaSFU call. Safe to call again.
        /// Routes the SDK's Console output to Godot's log and installs a native library resolver: Godot loads game
        /// assemblies from memory, so the runtime's default "next to the assembly" probe never finds the bridge.
        /// </summary>
        public static void Install()
        {
            lock (InstallLock)
            {
                if (_installed)
                {
                    return;
                }

                _installed = true;
                _mainThreadId = Thread.CurrentThread.ManagedThreadId;
                // Unity routes Console to its player log; Godot leaves it on the process stdout, which the editor's
                // Output panel and user://logs never see.
                Console.SetOut(new GodotLogWriter());
                NativeLibrary.SetDllImportResolver(typeof(MediaSfuNativePluginWebRtcEngine).Assembly, Resolve);
            }
        }

        /// <summary>Queue work for the main thread. Safe from any thread.</summary>
        public static void Post(Action work)
        {
            if (work != null)
            {
                MainThreadWork.Enqueue(work);
            }
        }

        /// <summary>Run queued work on the calling (main) thread. <see cref="MediaSfuRoom"/> calls this every frame.</summary>
        public static void Drain()
        {
            while (MainThreadWork.TryDequeue(out var work))
            {
                try
                {
                    work();
                }
                catch (Exception error)
                {
                    GD.PushError("[MediaSFU] " + error);
                }
            }
        }

        /// <summary>The add-on's folder name for this OS, under <c>res://addons/mediasfu/bin/</c>.</summary>
        public static string PlatformFolder =>
            OperatingSystem.IsWindows() ? "windows-x86_64"
            : OperatingSystem.IsMacOS() ? "macos"
            : OperatingSystem.IsAndroid() ? "android-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            : "linux-x86_64";

        private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (libraryName != NativeLibraryName)
            {
                return IntPtr.Zero;
            }

            var fileName = OperatingSystem.IsWindows() ? NativeLibraryName + ".dll"
                : OperatingSystem.IsMacOS() ? "lib" + NativeLibraryName + ".dylib"
                : "lib" + NativeLibraryName + ".so";

            // Order matters:
            // 1. res://addons/mediasfu/bin/<platform>/: editor runs (res:// is a real folder there).
            // 2. The folder GodotSharp.dll was loaded from: .godot/mono/temp/bin/<config> in the editor,
            //    data_<project>_<platform> in an export, where CopyToPublishDirectory puts the bridge.
            // 3. AppContext.BaseDirectory and 4. the executable's folder, for hosts that place it there.
            // A native library packed inside an exported .pck can't be loaded, so exports rely on 2.
            var tried = new List<string>();
            foreach (var directory in new[]
                     {
                         SafeGlobalize($"res://addons/mediasfu/bin/{PlatformFolder}"),
                         Path.GetDirectoryName(typeof(GodotObject).Assembly.Location),
                         AppContext.BaseDirectory,
                         Path.GetDirectoryName(OS.GetExecutablePath()),
                     })
            {
                if (string.IsNullOrEmpty(directory))
                {
                    continue;
                }

                var candidate = Path.GetFullPath(Path.Combine(directory, fileName));
                if (tried.Contains(candidate))
                {
                    continue;
                }

                tried.Add(candidate);
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                {
                    NativeLibraryPath = candidate;
                    NativeLibrarySearchLog = tried;
                    return handle;
                }
            }

            NativeLibrarySearchLog = tried;
            GD.PushWarning("[MediaSFU] Native bridge not found. Tried: " + string.Join("; ", tried));
            // Fall back to the platform's default search (PATH, system folders).
            return NativeLibrary.TryLoad(libraryName, assembly, searchPath, out var fallback) ? fallback : IntPtr.Zero;
        }

        private static string SafeGlobalize(string resPath)
        {
            try
            {
                // In an export, res:// is the .pck and globalizing it gives a path that does not exist on disk;
                // the File.Exists check above then skips it.
                return ProjectSettings.GlobalizePath(resPath);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>Sends a log line from the SDK to Godot's log (used by the client's log hook and the Console redirect).</summary>
        public static void WriteSdkLog(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            // Failures stay visible without verbose logging; the SDK's full packet traces do not.
            if (VerboseSdkLog || line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                GD.Print("[MediaSFU SDK] " + line);
            }
        }

        private sealed class GodotLogWriter : TextWriter
        {
            private readonly StringBuilder _line = new StringBuilder();

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                string complete = null;
                lock (_line)
                {
                    if (value == '\n')
                    {
                        complete = _line.ToString().TrimEnd('\r');
                        _line.Clear();
                    }
                    else
                    {
                        _line.Append(value);
                    }
                }

                if (complete != null)
                {
                    WriteSdkLog(complete);
                }
            }

            public override void Write(string value)
            {
                if (value == null)
                {
                    return;
                }

                foreach (var c in value)
                {
                    Write(c);
                }
            }

            public override void WriteLine(string value)
            {
                string pending;
                lock (_line)
                {
                    pending = _line.ToString();
                    _line.Clear();
                }

                WriteSdkLog(pending + (value ?? string.Empty));
            }
        }
    }
}
