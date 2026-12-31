using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Nezia.Native;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Nezia.Unity
{
    /// <summary>
    /// 進行中の非同期ロード 1 件。終わるまで元データを手放さない。
    ///
    /// <para>
    /// NEZIA のロード用スレッドは元データをコピーせずに読む。Unity のアセットの中身は、
    /// <c>AssetBundle.Unload(true)</c> (Addressables の解放も同じ) でいつでも消え、通知も無いので、
    /// そのまま渡してはいけない。固定した <c>byte[]</c>、コピー、呼び出し側が終わるまで残すと約束したものだけを渡す。
    /// </para>
    /// </summary>
    internal sealed class NeziaLoad
    {
        // NeziaNotification::kind (FFI の NEZIA_NOTIFICATION_*)。csbindgen は定数を出さない。
        private const byte NotificationBufferLoaded = 17;
        private const byte NotificationLoadFailed = 18;

        /// <summary>メインスレッドで読むロードに、1 フレームで使う時間の目安。</summary>
        private const double MainThreadBudgetMs = 1.0;

        // ロード用スレッドに渡したもの。キーはネイティブのロード ID。
        private static readonly Dictionary<uint, NeziaLoad> s_running = new();
        // メインスレッドで少しずつ読むもの。
        private static readonly Queue<NeziaLoad> s_queue = new();

        private readonly Action<NeziaLoad> _finished;
        private readonly List<AwaitableCompletionSource<NeziaBuffer>> _waiters = new(1);
        private uint _id;
        private GCHandle _pin;
        private NativeArray<byte> _copy;
#if UNITY_EDITOR
        private NativeArray<byte>.ReadOnly _borrowed; // 早すぎる解放の検出用
#endif
        private Object _owner;
        private Func<NeziaBuffer> _loadNow;

        /// <summary>結果。失敗なら <see cref="NeziaBuffer.Invalid"/>。</summary>
        internal NeziaBuffer Buffer { get; private set; } = NeziaBuffer.Invalid;
        internal bool IsDone { get; private set; }
        /// <summary>結果を使う相手がいなくなったか。待っている側には <see cref="OperationCanceledException"/> が届く。</summary>
        internal bool IsCancelled { get; private set; }

        /// <param name="finished">終わったときに、待っている側より先に呼ばれる。</param>
        private NeziaLoad(Action<NeziaLoad> finished) { _finished = finished; }

        // ─── 始める ──────────────────────────────────────────────

        /// <summary>エンコード済みの <c>byte[]</c>。終わるまで固定する。</summary>
        internal static unsafe NeziaLoad FromBytes(byte[] encoded, Action<NeziaLoad> finished = null)
        {
            var load = new NeziaLoad(finished) { _pin = GCHandle.Alloc(encoded, GCHandleType.Pinned) };
            return load.Track(LibNezia.nezia_buffer_load_from_memory_async(
                NeziaEngine.RequireHandle(), (byte*)load._pin.AddrOfPinnedObject(), (nuint)encoded.Length, null));
        }

        /// <summary>
        /// C# のヒープの外にあるエンコード済みのデータ。コピーしないので、終わるまで残すのは呼び出し側の責任。
        /// </summary>
        internal static unsafe NeziaLoad FromNative(NativeArray<byte>.ReadOnly encoded)
        {
            var load = new NeziaLoad(null);
#if UNITY_EDITOR
            load._borrowed = encoded;
#endif
            return load.Track(LibNezia.nezia_buffer_load_from_memory_async(
                NeziaEngine.RequireHandle(), (byte*)encoded.GetUnsafeReadOnlyPtr(), (nuint)encoded.Length, null));
        }

        /// <summary>Unity のアセットの中身。途中で消えてもよいように、コピーしてから渡す。</summary>
        internal static unsafe NeziaLoad FromCopy(
            NativeArray<byte> encoded, NeziaLoadOptions options, Action<NeziaLoad> finished)
        {
            var load = new NeziaLoad(finished) { _copy = new NativeArray<byte>(encoded, Allocator.Persistent) };
            return load.Track(LibNezia.nezia_buffer_load_from_memory_async(
                NeziaEngine.RequireHandle(), (byte*)load._copy.GetUnsafeReadOnlyPtr(), (nuint)encoded.Length, &options));
        }

        /// <summary>デコード済みのインターリーブ PCM。終わるまで固定する。</summary>
        internal static unsafe NeziaLoad FromPcm(float[] pcm, int channels, int sampleRate)
        {
            var load = new NeziaLoad(null) { _pin = GCHandle.Alloc(pcm, GCHandleType.Pinned) };
            return load.Track(LibNezia.nezia_buffer_load_from_pcm_async(
                NeziaEngine.RequireHandle(), (float*)load._pin.AddrOfPinnedObject(), (nuint)pcm.Length,
                (ushort)channels, (uint)sampleRate, null));
        }

        internal static unsafe NeziaLoad FromFile(string path)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(path);
            fixed (byte* p = bytes)
            {
                return new NeziaLoad(null).Track(LibNezia.nezia_buffer_load_async(
                    NeziaEngine.RequireHandle(), p, (nuint)bytes.Length, null));
            }
        }

        /// <summary>
        /// メインスレッドで、フレームの末尾に少しずつ読む。import した圧縮済みの音は検査とコピーだけで済み、
        /// ロード用スレッドに渡すためのコピーと手間が変わらないので、こちらを使う。
        /// </summary>
        /// <param name="owner">破棄されていたら読まない。</param>
        internal static NeziaLoad OnMainThread(Object owner, Func<NeziaBuffer> loadNow, Action<NeziaLoad> finished)
        {
            var load = new NeziaLoad(finished) { _owner = owner, _loadNow = loadNow };
            s_queue.Enqueue(load);
            return load;
        }

        private NeziaLoad Track(uint id)
        {
            if (id == 0)
            {
                ReleaseSource();
                throw new InvalidOperationException("[Nezia] 非同期ロードを始められませんでした。");
            }
            _id = id;
            s_running.Add(id, this);
            return this;
        }

        // ─── 待つ・やめる ────────────────────────────────────────

        internal Awaitable<NeziaBuffer> WaitAsync()
        {
            var waiter = new AwaitableCompletionSource<NeziaBuffer>();
            _waiters.Add(waiter);
            return waiter.Awaitable;
        }

        /// <summary>
        /// 終わるまでこの場で待つ。順番待ちなら、ほかのロードを待たずにすぐ読む。
        /// 待っている <c>LoadAsync</c> が再開するのは、フレームの末尾。
        /// </summary>
        internal unsafe void Complete()
        {
            if (IsDone) return;
            if (_loadNow != null)
            {
                Finish(_loadNow());
                return;
            }
            NeziaNotification n;
            var r = LibNezia.nezia_load_wait(NeziaEngine.RequireHandle(), _id, &n);
            NeziaException.ThrowIfError(r, "load wait");
            Finish(in n);
        }

        /// <summary>やめる。元データは、ロード用スレッドが読み終わってから手放す。</summary>
        internal unsafe void Cancel()
        {
            IsCancelled = true;
            if (_id != 0 && NeziaEngine.IsInitialized) LibNezia.nezia_load_cancel(NeziaEngine.RequireHandle(), _id);
        }

        /// <summary>使う相手がいなくなった結果を捨てる (<c>finished</c> から呼ぶ)。</summary>
        internal void Discard()
        {
            IsCancelled = true;
            if (Buffer.IsValid) Buffer.Unload();
            Buffer = NeziaBuffer.Invalid;
        }

        // ─── 終わり ──────────────────────────────────────────────

        private void Finish(in NeziaNotification n) => Finish(n.kind == NotificationBufferLoaded
            ? new NeziaBuffer(new NeziaBufferId { index = n.a, generation = n.b })
            : NeziaBuffer.Invalid);

        private void Finish(NeziaBuffer buffer)
        {
            if (IsDone) return;
            IsDone = true;
            Buffer = buffer;
            CheckBorrowed();
            ReleaseSource();
            _finished?.Invoke(this);
        }

        /// <summary>借りたデータが、読み終わる前に解放されていないか。ビルドではクラッシュしうるので Editor で知らせる。</summary>
        [Conditional("UNITY_EDITOR")]
        private void CheckBorrowed()
        {
#if UNITY_EDITOR
            if (!_borrowed.IsCreated) return;
            try { _ = _borrowed[0]; }
            catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
            {
                Debug.LogError("[Nezia] LoadFromBytesAsync に渡したデータが、読み終わる前に解放されました。" +
                               "ビルドではクラッシュすることがあります。await が終わってから解放してください。");
            }
            _borrowed = default;
#endif
        }

        private void ReleaseSource()
        {
            if (_pin.IsAllocated) _pin.Free();
            if (_copy.IsCreated) _copy.Dispose();
            _owner = null;
            _loadNow = null;
        }

        /// <summary>待っている側を再開する。ユーザーのコードが動く。</summary>
        private void Resume()
        {
            foreach (var waiter in _waiters)
            {
                if (IsCancelled) waiter.SetCanceled();
                else waiter.SetResult(Buffer);
            }
            _waiters.Clear();
        }

        // ─── フレームの末尾 (NeziaEnginePump) ────────────────────

        internal static bool IsLoadNotification(in NeziaNotification n)
            => n.kind is NotificationBufferLoaded or NotificationLoadFailed;

        /// <summary>
        /// ロードの結果を反映する。待っている側はまだ再開しない: 取り出した通知はネイティブに残っていないので、
        /// 同じ回の残りを反映する前にユーザーのコードが音を鳴らすと、<see cref="Complete"/> で待てない。
        /// </summary>
        internal static void OnNotified(in NeziaNotification n)
        {
            if (s_running.TryGetValue(n.c, out var load)) load.Finish(in n);
        }

        /// <summary><see cref="OnNotified"/> で反映した結果を、待っている側に届ける。</summary>
        internal static void ResumeNotified(in NeziaNotification n)
        {
            if (s_running.Remove(n.c, out var load)) load.Resume();
        }

        /// <summary>メインスレッドで読むものを、時間の目安まで読む (1 フレームに 1 件は必ず進める)。</summary>
        internal static void UpdateQueue()
        {
            if (s_queue.Count == 0) return;
            long start = Stopwatch.GetTimestamp();
            double msPerTick = 1000.0 / Stopwatch.Frequency;
            while (s_queue.TryDequeue(out var load))
            {
                if (!load.IsDone)
                {
                    if (load._owner == null) load.IsCancelled = true;
                    try
                    {
                        if (load.IsCancelled) load.Finish(NeziaBuffer.Invalid);
                        else load.Complete();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        load.Finish(NeziaBuffer.Invalid);
                    }
                }
                load.Resume();
                if ((Stopwatch.GetTimestamp() - start) * msPerTick >= MainThreadBudgetMs) break;
            }
        }

        /// <summary>エンジンの破棄の後に呼ぶ (ロード用スレッドは止まっている)。</summary>
        internal static void OnEngineShutdown()
        {
            var loads = new List<NeziaLoad>(s_running.Values);
            loads.AddRange(s_queue);
            s_running.Clear();
            s_queue.Clear();
            foreach (var load in loads)
            {
                load.IsCancelled = true;
                load.Finish(NeziaBuffer.Invalid);
            }
            foreach (var load in loads) load.Resume();
        }

        // ─── アセットの LoadAsync ────────────────────────────────

        /// <summary>まだ読んでいないクリップのロードを始める。</summary>
        internal static unsafe List<Awaitable<NeziaBuffer>> Begin(List<NeziaAudioClip> clips)
        {
            NeziaEngine.RequireHandle();
            var loads = new List<Awaitable<NeziaBuffer>>(clips.Count);
            foreach (var clip in clips)
                if (clip.BeginLoad() is { } load) loads.Add(load.WaitAsync());
            return loads;
        }

        /// <summary>すべて終わるまで待つ。1 つでも失敗していれば <c>false</c>。</summary>
        internal static async Awaitable<bool> WhenAll(List<Awaitable<NeziaBuffer>> loads)
        {
            bool ok = true;
            foreach (var load in loads) ok &= (await load).IsValid;
            return ok;
        }
    }
}
