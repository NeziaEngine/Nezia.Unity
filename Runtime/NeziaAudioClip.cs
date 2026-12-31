using System;
using System.Collections.Generic;
using Nezia.Native;
using Unity.Collections;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nezia.Unity
{
    /// <summary>
    /// Nezia 用オーディオアセット。
    ///
    /// <para>
    /// エンコード済みのバイト列（wav/ogg/flac/mp3、または圧縮した NZAD）と必要最小限のメタデータを保持する。
    /// 再生に使うデータは Nezia 側で確保され、Unity の <c>AudioClip</c> 経路は通らない。
    /// ビルドでは、Nezia 側へ読み込んだ時点で元のバイト列を解放する（同じ音声を 2 重に持たない）。
    /// </para>
    ///
    /// <para>
    /// 通常は <c>NeziaAudioImporter</c>（Editor）が <c>.wav .ogg .flac .mp3</c> を横取りして
    /// このアセットを生成する。ランタイム生成には <see cref="CreateFromBytes"/> を使う。
    /// </para>
    /// </summary>
    public sealed class NeziaAudioClip : NeziaSoundAsset
    {
        /// <summary>
        /// import したバイト列。<c>byte[]</c> だと C# のヒープに置かれ、大きな音声ではヒープが広がったまま
        /// 戻らないので、中身をネイティブ側に置く <see cref="TextAsset"/> で持つ。
        /// </summary>
        [SerializeField] internal TextAsset encodedData;
        [SerializeField] internal int sampleRate;
        [SerializeField] internal int channels;
        [SerializeField] internal int totalSamples;

#if UNITY_INCLUDE_TESTS
        /// <summary>
        /// テストが実行時に作った <see cref="encodedData"/>。アセットではないので <c>Resources.UnloadAsset</c> で外せない。
        /// </summary>
        internal static readonly HashSet<TextAsset> TestOnlyData = new();
#endif

        private const uint StoragePcm16 = 1; // NEZIA_BUFFER_STORAGE_PCM16

        // ネイティブの BufferId は (0, 0) も有効値 (最初に確保されるスロット) なので、
        // 「バッファをロード済みか」の判定を ID の sentinel 比較に頼らず、明示的な bool で持つ。
        // ネイティブエンジンが作り直されるとキャッシュした BufferId は無効になる。
        // Domain Reload オンの場合は OnEnable がキャッシュをクリアするが、Enter Play Mode で
        // Reload Domain がオフだと OnEnable / OnDisable がプレイセッションをまたいで呼ばれない。
        // そのため Editor 限定で _bufferGeneration に NeziaEngine.Generation を併せて記録し、
        // GetOrLoadBuffer の頭で世代不一致を検知して再ロードさせる。ビルドではエンジンが
        // 一度しか初期化されないため、この判定は不要なので #if UNITY_EDITOR で除外する。
        private NeziaBuffer _buffer
        {
            get => _handles.Buffer;
            set => _handles.Buffer = value;
        }
        private bool _bufferLoaded;
        private NeziaLoad _load; // 進行中の非同期ロード

        // CreateFromBytes で渡されたバイト列 (import したクリップと、ビルドで読み込んだ後は空)。
        private byte[] _runtimeBytes;

        // import したクリップは、圧縮するかを import の設定で決めている。
        private bool CreatedFromBytes => _runtimeBytes is { Length: > 0 };

        /// <summary>
        /// 読み込み前のバイト列。ビルドでは、読み込んだ後は空になる。
        /// </summary>
        internal ReadOnlySpan<byte> Encoded =>
            CreatedFromBytes ? _runtimeBytes : encodedData != null ? encodedData.GetData<byte>().AsReadOnlySpan() : default;

        /// <summary>
        /// ロード済みネイティブバッファのプールスロット index を返す (プロファイラの
        /// クリップ名逆引き用)。未ロード / 旧エンジン世代のキャッシュなら false。
        /// </summary>
        internal bool TryGetLoadedBufferIndex(out uint bufferIndex)
        {
            bufferIndex = 0;
#if UNITY_EDITOR
            if (_bufferLoaded && _bufferGeneration != NeziaEngine.Generation)
            {
                return false;
            }
#endif
            if (!_bufferLoaded || !_buffer.IsValid)
            {
                return false;
            }
            bufferIndex = _buffer.Id.index;
            return true;
        }
#if UNITY_EDITOR
        private int _bufferGeneration;
#endif

        /// <summary>このクリップの長さ（秒）。メタデータが揃っていない場合は 0。</summary>
        public override float Length => sampleRate > 0 ? (float)totalSamples / sampleRate : 0f;

        /// <summary>サンプリング周波数 (Hz)。</summary>
        public override int SampleRate => sampleRate;

        /// <summary>チャンネル数。</summary>
        public int Channels => channels;

        /// <summary>全サンプル数（チャンネルあたり）。</summary>
        public int TotalSamples => totalSamples;

        /// <summary>圧縮したデータ (NZAD) が持つ層の数 (1〜3)。圧縮していなければ 0。</summary>
        internal int CompressedLayers
        {
            get
            {
                var b = Encoded;
                // "NZAD", 版 (2 バイト), チャンネル数 (2), サンプルレート (4), 層の数 (2)
                return b.Length >= 32 && b[0] == 'N' && b[1] == 'Z' && b[2] == 'A' && b[3] == 'D' ? b[12] : 0;
            }
        }

        /// <summary>
        /// バイト列から実行時にクリップを生成する。
        /// Addressables / UnityWebRequest 等で取得したエンコード済みデータを渡す経路。
        /// メタデータはネイティブ側のロードまで未確定（0）になる。
        /// 読み終わるまで <paramref name="encoded"/> を書き換えないこと。ビルドでは読み終わると参照を手放すので、
        /// 呼び出し側も持ち続けなければ GC で回収される。
        /// </summary>
        public static NeziaAudioClip CreateFromBytes(byte[] encoded)
        {
            var clip = ScriptableObject.CreateInstance<NeziaAudioClip>();
            clip._runtimeBytes = encoded;
            return clip;
        }

        /// <summary>
        /// C# のヒープの外にあるデータ (<c>DownloadHandler.nativeData</c> など) を非同期に読み、すぐ鳴らせるクリップを作る。
        /// <c>byte[]</c> を作らないので、C# のヒープが広がらない (Editor では読み直しのために <c>byte[]</c> を残す)。
        /// 終わるまで <paramref name="encoded"/> を解放したり書き換えたりしないこと。ビルドではクラッシュしうる。
        /// </summary>
        /// <returns>
        /// 読み込んだクリップ。読めなければ <c>null</c>。途中でエンジンが終了すると <see cref="OperationCanceledException"/>。
        /// </returns>
        public static Awaitable<NeziaAudioClip> LoadFromBytesAsync(NativeArray<byte>.ReadOnly encoded)
        {
            byte[] keep = null;
            var load = NeziaBuffer.LoadFromBytesAsync(encoded);
#if UNITY_EDITOR
            keep = encoded.ToArray();
#endif
            return Create(load, keep);

            static async Awaitable<NeziaAudioClip> Create(Awaitable<NeziaBuffer> load, byte[] keep)
            {
                var buffer = await load;
                if (!buffer.IsValid) return null;
                var clip = CreateFromBytes(keep);
                clip.StoreBuffer(buffer);
                return clip;
            }
        }

        /// <summary>
        /// Nezia 側に PCM をロードしてバッファを取得する。多重呼び出しはキャッシュされる。
        /// <see cref="NeziaSoundAsset.LoadAsync"/> の途中なら、終わるまで待つ。
        /// </summary>
        public NeziaBuffer GetOrLoadBuffer()
        {
            ForgetOldEngine();
            if (_bufferLoaded) return _buffer;
            if (_load == null) return LoadNow();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (!IsQuickToLoad)
                Debug.LogWarning(
                    $"[Nezia] {name}: LoadAsync が終わる前に使われたため、読み終わるまでゲームを止めて待ちました。" +
                    "LoadAsync の完了を待ってから鳴らすと止まりません。", this);
#endif
            _load.Complete();
            return _buffer;
        }

        /// <summary>検査とコピーだけで読めるか (import した圧縮済みの音)。</summary>
        private bool IsQuickToLoad => !CreatedFromBytes && CompressedLayers > 0;

        /// <summary>非同期ロードを始める。進行中ならそれを返す。読み終わっているか、データが無ければ <c>null</c>。</summary>
        internal NeziaLoad BeginLoad()
        {
            ForgetOldEngine();
            if (_bufferLoaded || _load != null) return _load;
            if (Encoded.Length == 0) return null;
            if (CreatedFromBytes) _load = NeziaLoad.FromBytes(_runtimeBytes, FinishLoad);
            else if (IsQuickToLoad) _load = NeziaLoad.OnMainThread(this, LoadNow, FinishLoad);
            else _load = NeziaLoad.FromCopy(encodedData.GetData<byte>(), UncompressedOptions(), FinishLoad);
            return _load;
        }

        private void FinishLoad(NeziaLoad load)
        {
            // 途中で破棄された (AssetBundle.Unload(true) では OnDisable が呼ばれない)。
            if (this == null || _load != load)
            {
                load.Discard();
                return;
            }
            _load = null;
            if (load.IsCancelled) return;
            if (load.Buffer.IsValid) StoreBuffer(load.Buffer);
            else Debug.LogWarning($"[Nezia] {name}: 音声を読み込めませんでした (壊れているか、対応していない形式です)。", this);
        }

        private void ForgetOldEngine()
        {
#if UNITY_EDITOR
            // 世代不一致 = 旧エンジンに発行された BufferId を保持している状態。
            // 旧エンジンは既に free 済みでハンドルもろとも消えているので、
            // unload は呼ばずにフィールドだけリセットして再ロードに回す。
            if (_bufferLoaded && _bufferGeneration != NeziaEngine.Generation)
            {
                _buffer = NeziaBuffer.Invalid;
                _bufferLoaded = false;
                if (_proxyReader != null) { _proxyReader.Dispose(); _proxyReader = null; }
                _proxyClip = null;
            }
#endif
        }

        /// <summary>
        /// import の設定が「圧縮しない」なら 16bit のまま持つ (圧縮済みのデータには影響しない)。
        /// ほかの項目は既定値を受け取る。0 のままだと max_layer が「Base だけ」になり、上の層を捨てる。
        /// </summary>
        private static unsafe NeziaLoadOptions UncompressedOptions()
        {
            NeziaLoadOptions options;
            NeziaException.ThrowIfError(LibNezia.nezia_load_options_default(&options), "load options default");
            options.storage = StoragePcm16;
            return options;
        }

        /// <summary>この場で読む。</summary>
        private unsafe NeziaBuffer LoadNow()
        {
            var encoded = Encoded;
            if (encoded.Length == 0)
                return NeziaBuffer.Invalid;

            var engine = NeziaEngine.RequireHandle();
            var options = UncompressedOptions();
            fixed (byte* p = encoded)
            {
                var id = LibNezia.nezia_buffer_load_from_memory_ex(
                    engine, p, (nuint)encoded.Length, CreatedFromBytes ? null : &options);
                StoreBuffer(new NeziaBuffer(id));
            }
            return _buffer;
        }

        private void StoreBuffer(NeziaBuffer buffer)
        {
            if (_bufferLoaded) return;
            _buffer = buffer;
            _bufferLoaded = _buffer.IsValid;
            if (_bufferLoaded) NeziaAssetWatch.Watch(this, _handles);
#if UNITY_EDITOR
            // Editor ではプレイのたびにエンジンが作り直され、読み直しが要るので、元のデータを残す。
            _bufferGeneration = NeziaEngine.Generation;
#else
            if (!_bufferLoaded) return;
            // Nezia 側にコピーが済んだので、元のデータはもう要らない。
            _runtimeBytes = null;
            if (encodedData != null)
            {
                // このクリップが破棄されてからもう一度ロードされれば、データも一緒にロードされる。
#if UNITY_INCLUDE_TESTS
                if (TestOnlyData.Remove(encodedData)) DestroyImmediate(encodedData);
                else
#endif
                Resources.UnloadAsset(encodedData);
                encodedData = null;
            }
#endif
        }

        // Unity は ScriptableObject の managed state を Domain Reload 越しに保存するため、
        // _buffer / _bufferLoaded には作り直された前のエンジンの BufferId が残る。
        // OnEnable は DR 後に必ず呼ばれるので、ここでキャッシュを破棄して次回の
        // GetOrLoadBuffer で新エンジンに対し再ロードさせる。
        private void OnEnable()
        {
            _buffer = NeziaBuffer.Invalid;
            _bufferLoaded = false;
            ForgetRegistration();
        }

        // ─── NeziaSoundAsset 実装 ────────────────────────────────

        internal override void CollectClips(HashSet<Object> seen, List<NeziaAudioClip> clips)
        {
            if (seen.Add(this)) clips.Add(this);
        }

        private protected override unsafe bool RegisterSounds(
            Nezia.Native.NeziaEngine* engine, List<NeziaSoundId> owned,
            out NeziaSoundId main, out NeziaSoundId raw)
        {
            main = raw = InvalidSoundId;
            var buffer = GetOrLoadBuffer();
            if (!buffer.IsValid) return false;

            var effects = new List<NeziaClipEffect>();
            var sends = new List<NeziaClipSend>();
            var parameters = new List<NeziaClipGameParam>();
            var chain = AppendChain(engine, effects, sends, parameters);
            var clips = new[] { MainClipParams(buffer.Id, chain), RawClipParams(buffer.Id) };
            var ids = RegisterClips(engine, clips, effects, sends, parameters);
            foreach (var id in ids)
                if (IsValidSound(id)) owned.Add(id);
            main = ids[0];
            raw = ids[1];
            return IsValidSound(main) && IsValidSound(raw);
        }

        // ─── AudioClip 必須箇所への橋渡し ────────────────────────

        private AudioClip _proxyClip;
        private NeziaBufferReader _proxyReader;
        // pcmReadCallback / pcmSetPositionCallback はオーディオスレッドから呼ばれるので、
        // メインスレッドのフィールドアクセスは Volatile な long で frame offset を共有する。
        private long _proxyReadCursorFrames;
        private int _proxyChannels;

        /// <summary>
        /// Unity <c>AudioClip</c> が要求される箇所（Timeline AudioTrack・Animation Event・
        /// サードパーティアセット等）への橋渡し。
        ///
        /// <para>
        /// 内部的には <c>AudioClip.Create(stream: true, ...)</c> で PCM 実体を持たない
        /// <c>AudioClip</c> façade を遅延生成し、<c>pcmReadCallback</c> でネイティブの
        /// <see cref="NeziaBufferReader"/> から都度供給する。
        /// 補助手段であり、推奨は <see cref="NeziaAudioSource"/> 経由の直接利用。
        /// </para>
        /// </summary>
        public AudioClip AsAudioClip()
        {
            if (_proxyClip != null) return _proxyClip;

            // バッファをロードしてリーダーを開く。これでネイティブ側のメタデータが確定する。
            var buffer = GetOrLoadBuffer();
            if (buffer.IsValid) _proxyReader = buffer.OpenReader();

            // メタデータはリーダー優先、なければ Importer が書いたシリアライズ値、最後に既定値。
            int sr = (int)(_proxyReader?.SampleRate ?? 0);
            if (sr == 0) sr = sampleRate > 0 ? sampleRate : 44100;
            int ch = _proxyReader?.Channels ?? 0;
            if (ch == 0) ch = channels > 0 ? channels : 2;
            int total = (int)(_proxyReader?.TotalFrames ?? 0);
            if (total == 0) total = totalSamples > 0 ? totalSamples : sr;

            _proxyChannels = ch;
            _proxyReadCursorFrames = 0;

            _proxyClip = AudioClip.Create(
                name: name,
                lengthSamples: total,
                channels: ch,
                frequency: sr,
                stream: true,
                pcmreadercallback: ProxyPcmRead,
                pcmsetpositioncallback: ProxyPcmSetPosition);
            return _proxyClip;
        }

        // pcmReadCallback はオーディオスレッドから呼ばれる。NeziaBufferReader.Read は
        // lock-free なのでそのまま叩いてよい。EOF 到達時は dst 末尾を 0 埋め。
        private void ProxyPcmRead(float[] data)
        {
            var reader = _proxyReader;
            int ch = _proxyChannels;
            if (reader == null || ch <= 0)
            {
                for (int i = 0; i < data.Length; i++) data[i] = 0f;
                return;
            }

            ulong frameOffset = (ulong)System.Threading.Interlocked.Read(ref _proxyReadCursorFrames);
            int requested = (data.Length / ch) * ch; // チャンネル境界で切り捨て
            ulong written = reader.Read(data, frameOffset, requested);
            int writtenSamples = (int)written * ch;
            for (int i = writtenSamples; i < data.Length; i++) data[i] = 0f;

            System.Threading.Interlocked.Exchange(
                ref _proxyReadCursorFrames, (long)(frameOffset + written));
        }

        private void ProxyPcmSetPosition(int newPosition)
        {
            // newPosition は frame 単位で渡される (Unity 仕様)。
            System.Threading.Interlocked.Exchange(ref _proxyReadCursorFrames, newPosition);
        }

        // OnDisable は SO の破棄 / Domain Reload 直前 / Editor 終了時に呼ばれる。
        // DR 直前のときは「現在のエンジンの BufferId」が依然として有効なので、ここで unload しても
        // 次の OnEnable で _bufferLoaded がクリアされ、次回 GetOrLoadBuffer で再ロードされる。
        private void OnDisable()
        {
            // 登録はバッファを参照するので、バッファより先に解除する。
            InvalidateRegistration();
            _load?.Cancel();
            _load = null;
            if (_proxyReader != null) { _proxyReader.Dispose(); _proxyReader = null; }
            _proxyClip = null;

            if (_bufferLoaded && NeziaEngine.IsInitialized)
            {
                try { _buffer.Unload(); } catch { /* shutdown 順序によっては無視 */ }
            }
            _buffer = NeziaBuffer.Invalid;
            _bufferLoaded = false;
            NeziaNames.Remove(this);
        }
    }
}
