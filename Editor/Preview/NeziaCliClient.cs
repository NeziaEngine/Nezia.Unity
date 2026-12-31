using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Nezia.Unity.Editor.Preview
{
    /// <summary>
    /// IP-6: <c>nezia-cli</c> を <see cref="Process"/> 起動して stdout の 1 行 JSON を読む
    /// 薄いクライアント。gRPC / protobuf 依存は cli↔daemon 間に閉じており、
    /// Editor 側の契約は「サブコマンド + stdout の 1 行 JSON」のみ
    /// (nezia-core docs/design/cli/CONCEPT.md)。
    /// </summary>
    internal static class NeziaCliClient
    {
        private const string CliPathPrefsKey = "Nezia.Preview.CliPath";
        private const string DaemonPathPrefsKey = "Nezia.Preview.DaemonPath";

        /// <summary>cli 呼び出しのデフォルトタイムアウト (ms)。load は大きめに取る。</summary>
        private const int DefaultTimeoutMs = 10_000;

        // ─── バイナリ解決 ─────────────────────────────────────────

        /// <summary>
        /// nezia-cli のパスを解決する。優先順:
        /// 1. EditorPrefs (このマシンでの明示指定)
        /// 2. パッケージ同梱 <c>Editor/Bin~/{platform}/</c> (リリース配布経路)
        /// 3. 開発用フォールバック: プロジェクト隣接の nezia-core checkout
        /// </summary>
        internal static string ResolveCliPath() =>
            Resolve(CliPathPrefsKey, "nezia-cli", "nezia-cli/bin");

        /// <summary>nezia-daemon のパスを解決する (優先順は cli と同じ)。</summary>
        internal static string ResolveDaemonPath() =>
            Resolve(DaemonPathPrefsKey, "nezia-daemon", "target/debug");

        // ─── メインスレッド解決結果のキャッシュ ─────────────────────
        //
        // ResolveCliPath / ResolveDaemonPath は EditorPrefs / Application /
        // PackageInfo などメインスレッド専用 API に依存するため、バックグラウンド
        // スレッドから直接呼ぶと "can only be called from the main thread" で落ちる。
        // 非同期実行に入る前にメインスレッドで一度解決してここへ焼き、off-thread の
        // Run / daemon spawn はこのキャッシュだけを参照する。

        private static string _cachedCliPath;
        private static string _cachedDaemonPath;

        /// <summary>解決済み cli パス (キャッシュ)。<see cref="CacheResolvedPaths"/> 後に有効。</summary>
        internal static string CachedCliPath => _cachedCliPath;

        /// <summary>解決済み daemon パス (キャッシュ)。<see cref="CacheResolvedPaths"/> 後に有効。</summary>
        internal static string CachedDaemonPath => _cachedDaemonPath;

        /// <summary>
        /// cli / daemon パスをメインスレッドで解決してキャッシュする。非同期処理に
        /// 入る前に必ずメインスレッドから呼ぶこと。
        /// </summary>
        internal static void CacheResolvedPaths()
        {
            _cachedCliPath = ResolveCliPath();
            _cachedDaemonPath = ResolveDaemonPath();
        }

        /// <summary>EditorPrefs へバイナリパスを保存する (Settings UI / HelpBox から使用)。</summary>
        internal static void SetCliPath(string path)
        {
            EditorPrefs.SetString(CliPathPrefsKey, path);
            CacheResolvedPaths();
        }

        internal static void SetDaemonPath(string path)
        {
            EditorPrefs.SetString(DaemonPathPrefsKey, path);
            CacheResolvedPaths();
        }

        private static string Resolve(string prefsKey, string binaryName, string devSubdir)
        {
            var exe = Application.platform == RuntimePlatform.WindowsEditor
                ? binaryName + ".exe"
                : binaryName;

            var prefs = EditorPrefs.GetString(prefsKey, string.Empty);
            if (!string.IsNullOrEmpty(prefs) && File.Exists(prefs))
            {
                return prefs;
            }

            // パッケージ同梱 (Editor/Bin~/{platform}/)。リリースパイプラインが配置する。
            // チルダフォルダは Unity のアセット DB から除外されるため .exe が
            // PluginImporter に誤取り込みされない。resolvedPath ベースのファイル
            // アクセスなのでアセット DB 外でも問題なく届く。
            var packageRoot = GetPackageRoot();
            if (packageRoot != null)
            {
                var platform = Application.platform switch
                {
                    RuntimePlatform.OSXEditor => "macOS",
                    RuntimePlatform.WindowsEditor => "Windows",
                    _ => "Linux",
                };
                var bundled = Path.Combine(packageRoot, "Editor", "Bin~", platform, exe);
                if (File.Exists(bundled))
                {
                    EnsureExecutable(bundled);
                    return bundled;
                }
            }

            // 開発用フォールバック: {プロジェクト}/../nezia-core/{devSubdir}/{exe}
            var dev = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", "..", "nezia-core", devSubdir, exe));
            if (File.Exists(dev))
            {
                return dev;
            }

            return null;
        }

        private static string GetPackageRoot()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(NeziaCliClient).Assembly);
            return info?.resolvedPath;
        }

        /// <summary>exec bit 付与済みのパス (セッション内で chmod を繰り返さないため)。</summary>
        private static readonly System.Collections.Generic.HashSet<string> ExecutableEnsured = new();

        /// <summary>
        /// Unix 系で同梱バイナリに実行権限を保証する。UPM の tarball 展開経路や
        /// 一部のファイルコピーで exec bit が落ちることがあるための保険。
        /// (git 経由は mode を保持するので通常は no-op。)
        /// </summary>
        private static void EnsureExecutable(string path)
        {
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                return;
            }
            if (!ExecutableEnsured.Add(path))
            {
                return;
            }
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "/bin/chmod",
                    Arguments = $"+x \"{path}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(2000);
            }
            catch
            {
                // 失敗しても Run 側の PROCESS_ERROR で表面化するのでここでは握る。
            }
        }

        // ─── Editor の終了 ───────────────────────────────────────
        //
        // Run はスレッドプールでも動く。Unity が C# の実行環境を片付けた後に JsonUtility を呼ぶと、
        // Editor が終了時にクラッシュするので、終了が始まったら新しく呼ばないようにする。

        private static readonly object ParseGate = new();
        private static volatile bool _quitting;

        /// <summary>Editor の終了が始まったか。以降の <see cref="Run"/> は何もせず失敗を返す。</summary>
        internal static bool IsQuitting => _quitting;

        [InitializeOnLoadMethod]
        private static void WatchQuitting() => EditorApplication.quitting += BeginQuit;

        /// <summary>解析中のものがあれば終わるのを待つ (cli の応答は待たない)。</summary>
        internal static void BeginQuit()
        {
            lock (ParseGate) _quitting = true;
        }

        // ─── コマンド実行 ─────────────────────────────────────────

        /// <summary>cli の 1 行 JSON レスポンス。JsonUtility でパースする。</summary>
        [Serializable]
        internal sealed class Response
        {
            public bool ok;
            public string buffer;
            /// <summary>play / container play が返す Playing のハンドル (`<index>-<generation>`)。</summary>
            public string playing;
            public string container;
            public string version;
            public int pid;
            public int port;
            public float[] peaks;
            public Macro[] macros;
            public Effect[] effects;
            public Curve[] curves;
            public Error error;

            /// <summary>macro list の 1 件。</summary>
            [Serializable]
            internal sealed class Macro
            {
                public string name;
                public string label;
                public string description;
                public bool sound;
            }

            /// <summary>macro resolve が返すエフェクト (proto の EffectDef)。種類ごとの項目は 1 つだけ入っている。</summary>
            [Serializable]
            internal sealed class Effect
            {
                public string position;
                public EffectValues lowPass;
                public EffectValues highPass;
                public EffectValues reverb;
                public EffectValues compressor;

                internal (NeziaEffectKind kind, EffectValues values) Read()
                {
                    // JsonUtility は、JSON に無い項目にも既定値のオブジェクトを入れる。
                    if (!float.IsNaN(lowPass.cutoff)) return (NeziaEffectKind.LowPass, lowPass);
                    if (!float.IsNaN(highPass.cutoff)) return (NeziaEffectKind.HighPass, highPass);
                    if (!float.IsNaN(reverb.roomSize)) return (NeziaEffectKind.Reverb, reverb);
                    if (!float.IsNaN(compressor.thresholdDb)) return (NeziaEffectKind.Compressor, compressor);
                    throw new NotSupportedException("知らない種類のエフェクトです。パッケージを更新してください。");
                }
            }

            /// <summary>全種類のエフェクトの項目。JSON に無いものは NaN のまま。</summary>
            [Serializable]
            internal sealed class EffectValues
            {
                public float cutoff = float.NaN, q = float.NaN;
                public float roomSize = float.NaN, damping = float.NaN, wet = float.NaN, dry = float.NaN, width = float.NaN;
                public float thresholdDb = float.NaN, ratio = float.NaN, attackMs = float.NaN, releaseMs = float.NaN,
                    kneeDb = float.NaN, makeupDb = float.NaN;
            }

            /// <summary>macro resolve --points が返す、強さで動く項目の表。</summary>
            [Serializable]
            internal sealed class Curve
            {
                public int effect;
                public int effectParam;
                public float[] curve;
            }

            [Serializable]
            internal sealed class Error
            {
                public string code;
                public string msg;
            }

            /// <summary>失敗時の人間可読メッセージ。</summary>
            internal string ErrorText =>
                error == null ? "unknown error" : $"{error.code}: {error.msg}";
        }

        /// <summary>
        /// 単調増加のミリ秒時計 (<see cref="Stopwatch.GetTimestamp"/> ベース)。
        /// Unity の .NET プロファイルには Environment.TickCount64 が無いため自前で持つ。
        /// </summary>
        internal static long MonotonicMs =>
            Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);

        /// <summary>
        /// 直近に ok 応答を得た時刻 (<see cref="MonotonicMs"/>)。
        /// 「数秒前に成功しているなら daemon 生存確認の ping を省略する」判定に使う。
        /// </summary>
        internal static long LastSuccessTicks { get; private set; }

        /// <summary>
        /// cli を 1 コマンド実行して stdout の 1 行 JSON をパースする。
        /// 失敗 (バイナリ不在 / タイムアウト / パース不能) は ok=false の Response に畳む。
        /// port discovery は常に <c>--parent-pid {Editor の PID}</c> で行う
        /// (daemon は Editor を親として spawn されるため)。
        /// </summary>
        internal static Response Run(string arguments, int timeoutMs = DefaultTimeoutMs)
        {
            if (_quitting) return Fail("QUITTING", "Editor の終了中です。");

            // off-thread から呼ばれるためパス解決 (メインスレッド専用 API) はここでしない。
            // 呼び出し側がメインスレッドで CacheResolvedPaths() 済みである前提。
            var cli = _cachedCliPath;
            if (cli == null)
            {
                return Fail("CLI_NOT_FOUND",
                    "nezia-cli が見つかりません。Project Settings > Nezia か EditorPrefs でパスを指定してください。");
            }

            var editorPid = Process.GetCurrentProcess().Id;
            var psi = new ProcessStartInfo
            {
                FileName = cli,
                Arguments = $"--parent-pid {editorPid} {arguments}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // 省くと OS の設定で読む。Unity Hub から起動した Editor や Windows では、日本語が化ける。
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                CreateNoWindow = true,
            };

            try
            {
                using var process = Process.Start(psi);

                // stdout / stderr は非同期タスクで排水する。同期 ReadToEnd() だと
                // (a) cli 無応答時にタイムアウトが効かず無限ブロックする
                // (b) 読んでいない stderr のパイプが詰まると cli と相互デッドロックする
                // の 2 つのハング経路があり、StopLast / StopAll 経由ではメインスレッドが
                // 固まるため、WaitForExit(timeout) を唯一の待ち点にする。
                var stdoutTask = Observe(process.StandardOutput.ReadToEndAsync());
                var stderrTask = Observe(process.StandardError.ReadToEndAsync());

                if (!process.WaitForExit(timeoutMs))
                {
                    try { process.Kill(); } catch { /* 既に終了 */ }
                    // Kill 後にプロセス回収とパイプ排水を短時間だけ待つ。放置すると
                    // ReadToEndAsync が宙に浮き unobserved task exception になり得る。
                    try { process.WaitForExit(1000); } catch { /* 回収失敗は無視 */ }
                    try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); }
                    catch { /* 排水失敗・パイプ例外は無視 (Observe 済み) */ }
                    return Fail("TIMEOUT", $"nezia-cli {arguments} timed out ({timeoutMs}ms)");
                }

                // プロセス終了後はパイプが閉じるので短時間で完了する (保険の 1 秒上限)。
                if (!Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 1000))
                {
                    return Fail("TIMEOUT", $"nezia-cli {arguments}: output drain timed out");
                }

                var line = FirstLine(stdoutTask.Result);
                if (string.IsNullOrEmpty(line))
                {
                    return Fail("EMPTY_OUTPUT", $"nezia-cli {arguments}: no output");
                }
                Response response;
                lock (ParseGate)
                {
                    if (_quitting) return Fail("QUITTING", "Editor の終了中です。");
                    response = JsonUtility.FromJson<Response>(line);
                }
                if (response == null)
                {
                    return Fail("PARSE_ERROR", $"unparseable output: {line}");
                }
                if (response.ok)
                {
                    LastSuccessTicks = MonotonicMs;
                }
                return response;
            }
            catch (Exception e)
            {
                return Fail("PROCESS_ERROR", e.Message);
            }
        }

        /// <summary>
        /// タスクの例外を観測済みにしておく (fault 時の unobserved exception 化を防ぐ)。
        /// </summary>
        private static Task<string> Observe(Task<string> task)
        {
            task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return task;
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            var newline = text.IndexOf('\n');
            return (newline < 0 ? text : text.Substring(0, newline)).Trim();
        }

        private static Response Fail(string code, string msg) => new()
        {
            ok = false,
            error = new Response.Error { code = code, msg = msg },
        };
    }
}
