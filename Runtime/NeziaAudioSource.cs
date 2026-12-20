using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AOT;
using Nezia.Native;
using UnityEngine;
using UnityEngine.Audio;

namespace Nezia.Unity
{
    /// <summary>
    /// Unity 標準 <c>AudioSource</c> のドロップイン互換コンポーネント。
    ///
    /// <para>
    /// 主要なメソッド・プロパティのシグネチャを <c>AudioSource</c> に合わせる。
    /// 内部では Nezia の <c>nezia_source_*</c> API を呼び出す。
    /// </para>
    ///
    /// <para>
    /// <b>互換範囲</b>: 80% の使用ケースを標準コードのまま動かすことが目標。
    /// <c>reverbZoneMix</c> 等の高度な項目や、AudioMixer Snapshot は対象外。
    /// </para>
    /// </summary>
    [AddComponentMenu("Nezia/Nezia Audio Source")]
    public sealed class NeziaAudioSource : MonoBehaviour
    {
        // ─── Inspector 公開 ──────────────────────────────────────

        // 鳴らす対象。NeziaAudioClip / NeziaRandomContainer など NeziaSoundAsset 派生を受ける。
        [SerializeField] private NeziaSoundAsset _sound;
        [SerializeField, Range(0f, 1f)] private float _volume = 1f;
        [SerializeField, Range(-3f, 3f)] private float _pitch = 1f;
        [SerializeField] private bool _loop;
        [SerializeField] private bool _mute;
        [SerializeField] private bool _playOnAwake = true;
        [SerializeField, Range(0f, 1f)] private float _spatialBlend;
        [SerializeField] private float _minDistance = 1f;
        [SerializeField] private float _maxDistance = 500f;
        [SerializeField] private NeziaRolloffMode _rolloffMode = NeziaRolloffMode.InverseDistance;
        [SerializeField] private NeziaAttenuationCurveAsset _attenuationCurve;
        [SerializeField, Range(0f, 5f)] private float _dopplerLevel = 1f;
        [SerializeField, Range(0, 255)] private int _priority = 128;
        [SerializeField] private AudioMixerGroup _outputAudioMixerGroup;
        [SerializeField] private NeziaBusMap _busMap;
        [SerializeField] private NeziaMixerAsset _mixerAsset;
        [SerializeField] private string _outputBusName;

        // IP-4 (Clip-centric authoring): true のとき音響設定を sound asset 側に委譲する。
        // - volume / pitch は Clip 値への乗算 (scale) として動く
        // - loop / outputBus / spatial / attenuation / doppler / priority は per-property の
        //   `_overrideXxx` フラグで Clip 値か Source 値かを選択する
        // 既存プレハブでの破壊的変更を避けるため既定は false。新規 NeziaAudioSource では
        // 推奨値 true。マイグレーションコマンドは PR-C で提供予定。
        [SerializeField,
         Tooltip("ON: 音響設定を Clip (NeziaSoundAsset) に委譲し、Source.volume/pitch は scale として効く。" +
                 "OFF (互換モード): Source 側の値が直接最終値になる従来挙動。")]
        private bool _useClipDefaults;

        // ─── Per-property override（IP-4 PR-B） ──────────────────
        //
        // useClipDefaults=true のとき Source プロパティを Clip 値の上から override するか決めるフラグ群。
        // 既定はすべて false = Clip 値を採用。Source の対応 setter (e.g. `source.spatialBlend = 1f`) を
        // 呼ぶと暗黙に true に切り替わるため、従来のスクリプト記述で違和感なく override できる。
        // useClipDefaults=false (legacy) のときは互換挙動が支配するためフラグは無視される。
        [SerializeField, Tooltip("Source.outputBus を Clip より優先する。")]
        private bool _overrideOutputBus;
        [SerializeField, Tooltip("Source の spatialBlend / 距離 / rolloff を Clip より優先する。")]
        private bool _overrideSpatial;
        [SerializeField, Tooltip("Source.attenuationCurve を Clip より優先する。")]
        private bool _overrideAttenuation;
        [SerializeField, Tooltip("Source.dopplerLevel を Clip より優先する。")]
        private bool _overrideDoppler;
        [SerializeField, Tooltip("Source.priority を Clip より優先する。")]
        private bool _overridePriority;
        [SerializeField, Tooltip("Source.loop を Clip より優先する。")]
        private bool _overrideLoop;

        // ─── ランタイム状態 ──────────────────────────────────────

        // ネイティブ側の INVALID は { index: u32::MAX, generation: 0 }。
        // (0, 0) は最初に確保された有効 ID なので INVALID 判定に使ってはいけない。
        private static readonly NeziaEntityId InvalidEntityId =
            new NeziaEntityId { index = uint.MaxValue, generation = 0 };

        private NeziaEntityId _spawnedSource = InvalidEntityId;

        private static readonly NeziaEmitterId InvalidEmitterId =
            new NeziaEmitterId { index = uint.MaxValue, generation = 0 };

        /// <summary>
        /// この Source (GameObject) のエミッター。位置・速度・向きはボイスではなくエミッターが持つ。
        /// 最初の再生で取得し、無効化 (OnDisable) で破棄する。上限で取れなかった場合は
        /// グローバルエミッター (位置なし) で鳴らす (<see cref="_ownsEmitter"/> = false)。
        /// </summary>
        private NeziaEmitterId _emitter = InvalidEmitterId;
        private bool _ownsEmitter;
        private static bool s_warnedEmitterLimit;

        /// <summary>
        /// 現在 spawn 中のネイティブソースハンドル (プロファイラの行 → GameObject
        /// 逆引き用)。未再生時は index = uint.MaxValue。
        /// </summary>
        internal NeziaEntityId SpawnedSourceId => _spawnedSource;

        /// <summary>
        /// Clip 値より Source 値が優先されているプロパティ群 (プロファイラの Override 表示用)。
        /// <see cref="useClipDefaults"/> が OFF (互換モード) のときは Source 値が常に最終値で
        /// override の概念が無いため <see cref="NeziaSourceOverrides.None"/> を返す。
        /// </summary>
        internal NeziaSourceOverrides ActiveOverrides
        {
            get
            {
                if (!_useClipDefaults) return NeziaSourceOverrides.None;
                var o = NeziaSourceOverrides.None;
                if (_overrideOutputBus) o |= NeziaSourceOverrides.OutputBus;
                if (_overrideSpatial) o |= NeziaSourceOverrides.Spatial;
                if (_overrideAttenuation) o |= NeziaSourceOverrides.Attenuation;
                if (_overrideDoppler) o |= NeziaSourceOverrides.Doppler;
                if (_overridePriority) o |= NeziaSourceOverrides.Priority;
                if (_overrideLoop) o |= NeziaSourceOverrides.Loop;
                return o;
            }
        }
        private bool _isPlaying;
        private bool _isPaused;

        // ネイティブ完了コールバックから自分自身を辿るためのトークン。
        // GCHandle を直接 userData に渡すと、Free 後に slot が再利用された際に
        // 過去 enqueue 済みイベントが新しい "different domain" の Target を指してしまう
        // (ManagedThreadId が変わって発火元の domain と一致しない) 問題があるため、
        // ここでは long トークンを userData に渡し、辞書経由で GCHandle を引く。
        // Stop 時は辞書から token を消すだけ。stale event は Remove が false で silent return。
        private long _finishToken;

        private static readonly object s_finishTokensLock = new object();
        private static long s_nextFinishToken = 1;
        private static readonly Dictionary<long, GCHandle> s_finishTokens =
            new Dictionary<long, GCHandle>();

        // NeziaSpatialUpdater 上での自分の index。-1 = 未登録。
        // spatial > 0 で Play 中のときだけ登録され、Stop / 自然終了 / Disable で解除される。
        // updater 側 swap-back で index が変わると NotifySpatialIndexChanged が呼ばれる。
        private int _spatialIndex = -1;

        private bool HasLiveSource => _spawnedSource.index != uint.MaxValue;

        /// <summary>カスタム距離減衰カーブのアセット。未設定なら <see cref="rolloffMode"/> が使われる。</summary>
        public NeziaAttenuationCurveAsset attenuationCurve
        {
            get => _attenuationCurve;
            set { _attenuationCurve = value; _overrideAttenuation = true; }
        }

        // ─── AudioSource 互換 API ────────────────────────────────

        /// <summary>
        /// 再生対象。<see cref="NeziaAudioClip"/>（単発）でも
        /// <see cref="NeziaRandomContainer"/>（ランダム選択）でも受け取れる。
        /// </summary>
        public NeziaSoundAsset sound
        {
            get => _sound;
            set => _sound = value;
        }

        /// <summary>
        /// Clip-centric モード切替。<c>true</c> なら音響設定を sound asset に委譲する。
        /// 既定 <c>false</c>（後方互換）。新規セットアップでは <c>true</c> 推奨。
        /// </summary>
        public bool useClipDefaults { get => _useClipDefaults; set => _useClipDefaults = value; }

        // Clip 由来の volume / pitch を取得するヘルパ。useClipDefaults=false や asset 未設定なら 1。
        private float ClipVolume()
        {
            if (!_useClipDefaults) return 1f;
            var s = _sound;
            return s != null ? s.Volume : 1f;
        }

        private float ClipPitch()
        {
            if (!_useClipDefaults) return 1f;
            var s = _sound;
            return s != null ? s.Pitch : 1f;
        }

        /// <summary>
        /// 音量 (0.0〜1.0)。<c>AudioSource.volume</c> 互換。
        /// <see cref="useClipDefaults"/> が ON のときは Clip 基準音量への乗算 (scale) として
        /// ネイティブへ渡す（最終ゲイン = Clip.Volume × this.volume）。
        /// </summary>
        public unsafe float volume
        {
            get => _volume;
            set
            {
                _volume = Mathf.Clamp01(value);
                if (HasLiveSource)
                {
                    var final = (_mute ? 0f : _volume) * ClipVolume();
                    var r = LibNezia.nezia_source_set_volume(
                        NeziaEngine.RequireHandle(), _spawnedSource, final);
                    NeziaException.ThrowIfError(r, "set source volume");
                }
            }
        }

        /// <summary>
        /// ピッチ。<c>AudioSource.pitch</c> 互換。
        /// <see cref="useClipDefaults"/> が ON のときは Clip 基準ピッチへの乗算 (scale)。
        /// </summary>
        public unsafe float pitch
        {
            get => _pitch;
            set
            {
                _pitch = value;
                if (HasLiveSource)
                {
                    var r = LibNezia.nezia_source_set_pitch(
                        NeziaEngine.RequireHandle(), _spawnedSource, _pitch * ClipPitch());
                    NeziaException.ThrowIfError(r, "set source pitch");
                }
            }
        }

        /// <summary>ループ再生。<c>AudioSource.loop</c> 互換。</summary>
        public unsafe bool loop
        {
            get => _loop;
            set
            {
                _loop = value;
                _overrideLoop = true;
                if (HasLiveSource)
                {
                    var r = LibNezia.nezia_source_set_loop(
                        NeziaEngine.RequireHandle(), _spawnedSource, _loop ? (byte)1 : (byte)0);
                    NeziaException.ThrowIfError(r, "set source loop");
                }
            }
        }

        /// <summary>ミュート。<c>AudioSource.mute</c> 互換。</summary>
        public unsafe bool mute
        {
            get => _mute;
            set
            {
                _mute = value;
                if (HasLiveSource)
                {
                    var final = (_mute ? 0f : _volume) * ClipVolume();
                    var r = LibNezia.nezia_source_set_volume(
                        NeziaEngine.RequireHandle(), _spawnedSource, final);
                    NeziaException.ThrowIfError(r, "set source volume (mute)");
                }
            }
        }

        /// <summary>2D/3D ブレンド (0=2D, 1=3D)。<c>AudioSource.spatialBlend</c> 互換。</summary>
        public float spatialBlend
        {
            get => _spatialBlend;
            set { _spatialBlend = Mathf.Clamp01(value); _overrideSpatial = true; }
        }

        /// <summary>距離減衰の最小距離。</summary>
        public float minDistance
        {
            get => _minDistance;
            set { _minDistance = value; _overrideSpatial = true; }
        }

        /// <summary>距離減衰の最大距離。</summary>
        public float maxDistance
        {
            get => _maxDistance;
            set { _maxDistance = value; _overrideSpatial = true; }
        }

        /// <summary>距離減衰モデル。</summary>
        public NeziaRolloffMode rolloffMode
        {
            get => _rolloffMode;
            set { _rolloffMode = value; _overrideSpatial = true; }
        }

        /// <summary>
        /// Doppler 効果の強度。<c>AudioSource.dopplerLevel</c> 互換。
        /// Unity 同様 0〜5 の範囲。ネイティブ側は [0, 1] にクランプされる
        /// （1.0 で物理計算を完全適用、0.0 で無効）。
        /// </summary>
        public unsafe float dopplerLevel
        {
            get => _dopplerLevel;
            set
            {
                _dopplerLevel = Mathf.Clamp(value, 0f, 5f);
                _overrideDoppler = true;
                if (HasLiveSource)
                {
                    var r = LibNezia.nezia_source_set_doppler_level(
                        NeziaEngine.RequireHandle(), _spawnedSource, _dopplerLevel);
                    NeziaException.ThrowIfError(r, "set source doppler level");
                }
            }
        }

        /// <summary>
        /// 再生優先度。<c>AudioSource.priority</c> 互換で 0=最高、255=最低 を維持する。
        /// Unity 標準は名目上 0..256 だが、Nezia ネイティブは <c>u8</c> なので
        /// 0..255 を 1 段階ずつ使い切る範囲に統一している。
        /// 範囲外の値は <see cref="Mathf.Clamp(int, int, int)"/> で 0..255 に切り詰められる。
        ///
        /// <para>
        /// ネイティブ層は Wwise / CRI ADX2 互換 (高い値=高優先) に切り替わったため、
        /// 統合層で <c>255 - unity_priority</c> で写像してから FFI に渡す。
        /// </para>
        /// </summary>
        public unsafe int priority
        {
            get => _priority;
            set
            {
                _priority = Mathf.Clamp(value, 0, 255);
                _overridePriority = true;
                if (HasLiveSource)
                {
                    var r = LibNezia.nezia_source_set_priority(
                        NeziaEngine.RequireHandle(), _spawnedSource, ToNativePriority(_priority));
                    NeziaException.ThrowIfError(r, "set source priority");
                }
            }
        }

        // Unity (低い値=高優先) → ネイティブ Wwise/ADX2 (高い値=高優先) への写像。
        private static byte ToNativePriority(int unityPriority) => (byte)(255 - unityPriority);

        /// <summary>起動時に自動再生するか。<c>AudioSource.playOnAwake</c> 互換。</summary>
        public bool playOnAwake { get => _playOnAwake; set => _playOnAwake = value; }

        /// <summary>
        /// 出力先 <see cref="NeziaBus"/>。<c>AudioSource.outputAudioMixerGroup</c> の代替。
        /// 未設定（<see cref="NeziaBus.Invalid"/>）の場合はマスターバスへ送られる。
        /// 代入時に override flag が立つので、useClipDefaults=true でも Source 側が優先される。
        /// </summary>
        private NeziaBus _outputBusValue = NeziaBus.Invalid;
        public NeziaBus outputBus
        {
            get => _outputBusValue;
            set { _outputBusValue = value; _overrideOutputBus = true; }
        }

        /// <summary>
        /// <c>AudioSource.outputAudioMixerGroup</c> 互換。<see cref="NeziaBusMap"/> が
        /// 設定されていればそれ経由で対応する <see cref="NeziaBus"/> に解決される。
        /// </summary>
        public AudioMixerGroup outputAudioMixerGroup
        {
            get => _outputAudioMixerGroup;
            set
            {
                _outputAudioMixerGroup = value;
                outputBus = (_busMap != null && value != null)
                    ? _busMap.Resolve(value)
                    : NeziaBus.Invalid;
            }
        }

        /// <summary>MixerGroup → Bus 解決に使うマップ。シーン内で共通のものを参照させる。</summary>
        public NeziaBusMap busMap
        {
            get => _busMap;
            set { _busMap = value; outputAudioMixerGroup = _outputAudioMixerGroup; }
        }

        /// <summary>
        /// バスツリー設計用 ScriptableObject（IP-1）。設定されている場合は <see cref="outputBusName"/>
        /// で指定されたバスを優先し、未設定なら <see cref="busMap"/> 経路にフォールバックする。
        /// </summary>
        public NeziaMixerAsset mixerAsset
        {
            get => _mixerAsset;
            set { _mixerAsset = value; ResolveOutputBusFromAsset(); }
        }

        /// <summary>
        /// <see cref="mixerAsset"/> 内で参照するバスの論理名。空文字なら master 直下扱い。
        /// </summary>
        public string outputBusName
        {
            get => _outputBusName;
            set { _outputBusName = value; ResolveOutputBusFromAsset(); }
        }

        private void ResolveOutputBusFromAsset()
        {
            if (_mixerAsset != null && !string.IsNullOrEmpty(_outputBusName))
                outputBus = _mixerAsset.Resolve(_outputBusName);
        }

        /// <summary>
        /// 現在再生中か。<c>AudioSource.isPlaying</c> 互換。
        ///
        /// <para>
        /// ローカル状態 (<c>_isPlaying</c>) を返す。Stop / 自然終了コールバック /
        /// Pause で正しく追従するので、これで信頼できる。
        /// <c>nezia_source_is_alive</c> はスナップショット参照のため直近 spawn を
        /// 反映できないレースがあり、<c>isPlaying</c> の根拠には使わない。
        /// </para>
        /// </summary>
        public bool isPlaying => _isPlaying && !_isPaused;

        /// <summary>
        /// 再生位置 (秒)。<c>AudioSource.time</c> 互換。
        /// 内部では <c>nezia_source_seek / get_position</c> をフレーム単位で呼ぶ。
        /// クリップの <see cref="NeziaAudioClip.SampleRate"/> が 0 の場合は 44100 を仮定する。
        /// </summary>
        public unsafe float time
        {
            get
            {
                if (!HasLiveSource) return 0f;
                float frames;
                var r = LibNezia.nezia_source_get_position(
                    NeziaEngine.RequireHandle(), _spawnedSource, &frames);
                if (r != NeziaResult.Ok) return 0f;
                var asset = _sound;
                int sr = (asset != null && asset.SampleRate > 0) ? asset.SampleRate : 44100;
                return frames / sr;
            }
            set
            {
                if (!HasLiveSource) return;
                var asset = _sound;
                int sr = (asset != null && asset.SampleRate > 0) ? asset.SampleRate : 44100;
                var r = LibNezia.nezia_source_seek(
                    NeziaEngine.RequireHandle(), _spawnedSource, value * sr);
                NeziaException.ThrowIfError(r, "seek source");
            }
        }

        /// <summary>クリップ／コンテナを再生する。<c>AudioSource.Play()</c> 互換。</summary>
        public void Play() => PlayAtFrame(0);

        /// <summary>
        /// <paramref name="delay"/> 秒後に再生する。<c>AudioSource.PlayDelayed()</c> 互換。
        /// 発音開始はサンプル単位で正確 (NEZIA の DSP 時計基準)。<c>delay &lt;= 0</c> なら即時再生。
        /// </summary>
        public void PlayDelayed(float delay)
        {
            if (delay <= 0f)
            {
                PlayAtFrame(0);
                return;
            }
            PlayScheduled(NeziaEngine.DspTime + delay);
        }

        /// <summary>
        /// DSP 時刻 <paramref name="time"/> (秒) に再生する。<c>AudioSource.PlayScheduled()</c> 相当で、
        /// 発音開始はサンプル単位で正確。
        /// <para>
        /// <b>時計は <see cref="NeziaEngine.DspTime"/></b> (NEZIA のオーディオスレッドが進める時計)。
        /// Unity の <c>AudioSettings.dspTime</c> とは別の時計なので、既存コードの
        /// <c>AudioSettings.dspTime + x</c> は <c>NeziaEngine.DspTime + x</c> に置き換えること。
        /// 過去の時刻を指定した場合は即時再生になる。
        /// </para>
        /// </summary>
        public void PlayScheduled(double time)
        {
            double frame = time * NeziaEngine.OutputSampleRate;
            // 0 は「即時」の予約値なので、正の時刻は最低 1 frame に丸める。
            ulong startFrame = frame <= 0.0 ? 0UL : Math.Max(1UL, (ulong)Math.Round(frame));
            PlayAtFrame(startFrame);
        }

        /// <summary>再生の共通本体。<paramref name="startDspFrame"/> = 0 で即時再生。</summary>
        private unsafe void PlayAtFrame(ulong startDspFrame)
        {
            var asset = _sound;
            if (asset == null) return;

            // 既存ソースがあれば停止してから新規 spawn する（AudioSource.Play の再起動セマンティクス）
            if (HasLiveSource) StopInternal();

            var engine = NeziaEngine.RequireHandle();
            if (!asset.TryGetSounds(engine, out var mainSound, out var rawSound)) return;

            // ── 鳴り方の決め方 ─────────────────────────────────────
            //
            // useClipDefaults=true : Clip (main) の既定値で鳴らし、override フラグの立った項目だけを
            //                        エミッターの上書きで差し替える。volume / pitch は Clip 値への倍率。
            // useClipDefaults=false: 素の Clip (raw: 音量 1・マスター・2D) を鳴らし、Source の値を
            //                        すべてエミッターの上書きと倍率で渡す (AudioSource のドロップイン互換)。
            var sound = _useClipDefaults ? mainSound : rawSound;
            float volumeScale = _mute ? 0f : _volume;
            float pitchScale = _pitch;

            bool effectiveLoop = !_useClipDefaults ? _loop : (_overrideLoop ? _loop : asset.Loop);
            bool spatial = (_useClipDefaults && !_overrideSpatial ? asset.SpatialBlend : _spatialBlend) > 0f;

            var emitter = EnsureEmitter(engine);
            SyncEmitterOverride(engine, asset);
            // 位置は再生より先に書く (共有状態は即時反映、再生はコマンドで次のコールバック)。
            // こうすると最初のコールバックから正しい位置で鳴る。
            if (spatial && _ownsEmitter) WriteTransformNow(engine);

            // 自然終了をネイティブから受け取るためのコールバック登録。
            // looping のときは終了通知が発火しないので、コールバック登録自体を省略してよい。
            delegate* unmanaged[Cdecl]<void*, void> cb = null;
            void* userData = null;
            if (!effectiveLoop)
            {
                var handle = GCHandle.Alloc(this, GCHandleType.Weak);
                long token;
                lock (s_finishTokensLock)
                {
                    token = s_nextFinishToken++;
                    s_finishTokens[token] = handle;
                }
                _finishToken = token;
                userData = (void*)(IntPtr)token;
                cb = (delegate* unmanaged[Cdecl]<void*, void>)s_finishCallbackPtr;
            }

            var src = LibNezia.nezia_sound_play(
                engine, sound, emitter, startDspFrame, volumeScale, pitchScale, cb, userData);
            if (src.index == uint.MaxValue)
            {
                // SPSC リング満杯または MAX_SOURCES 到達。
                FreeFinishToken();
                return; // INVALID
            }

            _spawnedSource = src;
            _isPlaying = true;
            _isPaused = false;
            if (spatial) PushPosition();
        }

        // ─── Source Override (エミッターの上書き) ─────────────────
        //
        // 上書きはエミッターに保存され、以後このエミッターで鳴らす音すべてに効く。値が変わった
        // ときだけネイティブへ送る (毎回の再生では送らない)。
        private NeziaEmitterOverride _sentOverride;
        private bool _overrideSent;
        // Source 側のカスタム減衰カーブ。上書きで使っている間は保持し、カーブが替わったときと
        // エミッターを手放すときに破棄する (鳴っている音が参照しているので再生ごとには作らない)。
        private NeziaAttenuationCurveAsset _overrideCurveAsset;
        private NeziaAttenuationCurve _overrideCurve = NeziaAttenuationCurve.Invalid;

        private unsafe void SyncEmitterOverride(Nezia.Native.NeziaEngine* engine, NeziaSoundAsset asset)
        {
            // グローバルエミッター (エミッター数の上限で取れなかった場合) は全員が共有するので上書きしない。
            if (!_ownsEmitter) return;
            var o = BuildOverride(engine, asset);
            if (_overrideSent && OverrideEquals(o, _sentOverride)) return;
            var r = LibNezia.nezia_emitter_set_override(engine, _emitter, &o);
            if (r != NeziaResult.Ok)
            {
                Debug.LogWarning($"[Nezia] {name}: Source の上書きを設定できませんでした ({r})。", this);
                return;
            }
            _sentOverride = o;
            _overrideSent = true;
        }

        private unsafe NeziaEmitterOverride BuildOverride(Nezia.Native.NeziaEngine* engine, NeziaSoundAsset asset)
        {
            bool legacy = !_useClipDefaults;
            var o = new NeziaEmitterOverride
            {
                model = NeziaAttenuationModel.None,
                min_distance = 1f,
                max_distance = 500f,
                rolloff = 1f,
                doppler_level = 1f,
                output_bus = InvalidEntityId,
                curve = new NeziaAttenuationCurveId { index = uint.MaxValue, generation = 0 },
            };

            if (legacy || (_overrideOutputBus && outputBus.IsValid))
            {
                o.mask |= NeziaEmitterOverrides.OutputBus;
                o.output_bus = outputBus.IsValid ? outputBus.Id : LibNezia.nezia_engine_master_bus(engine);
            }
            if (legacy || _overrideLoop)
            {
                o.mask |= NeziaEmitterOverrides.Loop;
                o.looping = _loop ? (byte)1 : (byte)0;
            }
            if (legacy || _overridePriority)
            {
                o.mask |= NeziaEmitterOverrides.Priority;
                o.priority = ToNativePriority(_priority);
            }
            if (legacy || _overrideDoppler)
            {
                o.mask |= NeziaEmitterOverrides.Doppler;
                o.doppler_level = _dopplerLevel;
            }
            // 3D とカーブは減衰モデルを通じて絡むので、どちらかを上書きするときは 3D 一式を送る。
            if (legacy || _overrideSpatial || _overrideAttenuation)
            {
                bool src = legacy || _overrideSpatial;
                float blend = src ? _spatialBlend : asset.SpatialBlend;
                var rolloffMode = src ? _rolloffMode : asset.RolloffMode;
                var curve = (legacy || _overrideAttenuation)
                    ? SourceCurve(_attenuationCurve)
                    : asset.RegisteredCurve;
                o.mask |= NeziaEmitterOverrides.Spatial;
                o.spatial = blend > 0f ? (byte)1 : (byte)0;
                o.model = curve.IsValid ? NeziaAttenuationModel.Custom : rolloffMode.ToNative();
                o.min_distance = src ? _minDistance : asset.MinDistance;
                o.max_distance = src ? _maxDistance : asset.MaxDistance;
                if (curve.IsValid)
                {
                    o.mask |= NeziaEmitterOverrides.Curve;
                    o.curve = curve.Id;
                }
            }
            return o;
        }

        // Source 側のカーブアセットをネイティブに確保する (アセットが替わったときだけ作り直す)。
        private NeziaAttenuationCurve SourceCurve(NeziaAttenuationCurveAsset curveAsset)
        {
            if (curveAsset == _overrideCurveAsset && (curveAsset == null || _overrideCurve.IsValid))
                return _overrideCurve;
            DestroyOverrideCurve();
            _overrideCurveAsset = curveAsset;
            if (curveAsset != null) _overrideCurve = curveAsset.ToNative();
            return _overrideCurve;
        }

        private void DestroyOverrideCurve()
        {
            if (_overrideCurve.IsValid && NeziaEngine.IsInitialized) _overrideCurve.Destroy();
            _overrideCurve = NeziaAttenuationCurve.Invalid;
            _overrideCurveAsset = null;
        }

        private static bool OverrideEquals(in NeziaEmitterOverride a, in NeziaEmitterOverride b)
            => a.mask == b.mask && a.looping == b.looping && a.priority == b.priority
               && a.spatial == b.spatial && a.output_bus.index == b.output_bus.index
               && a.output_bus.generation == b.output_bus.generation && a.model == b.model
               && a.min_distance == b.min_distance && a.max_distance == b.max_distance
               && a.rolloff == b.rolloff && a.doppler_level == b.doppler_level
               && a.curve.index == b.curve.index && a.curve.generation == b.curve.generation;

        /// <summary>
        /// 指定クリップをワンショット再生する（現在の再生は維持）。
        /// fire-and-forget なため Stop / Pause の対象外。
        /// </summary>
        public unsafe void PlayOneShot(NeziaAudioClip oneShot, float volumeScale = 1f)
        {
            if (oneShot == null) return;
            var engine = NeziaEngine.RequireHandle();
            if (!oneShot.TryGetSounds(engine, out _, out var raw)) return;
            var v = (_mute ? 0f : _volume) * volumeScale;

            // AudioSource.PlayOneShot と同じく、この Source の出力バス・ピッチで 2D・ループなしで鳴らす。
            // この再生だけのエミッターに上書きを載せ、鳴らしたらすぐ破棄する (ボイスは最後まで鳴る)。
            var emitter = LibNezia.nezia_emitter_create(engine);
            if (emitter.index == uint.MaxValue) return;
            var o = new NeziaEmitterOverride
            {
                mask = NeziaEmitterOverrides.Loop,
                output_bus = InvalidEntityId,
                curve = new NeziaAttenuationCurveId { index = uint.MaxValue, generation = 0 },
            };
            if (outputBus.IsValid)
            {
                o.mask |= NeziaEmitterOverrides.OutputBus;
                o.output_bus = outputBus.Id;
            }
            LibNezia.nezia_emitter_set_override(engine, emitter, &o);
            LibNezia.nezia_sound_play(engine, raw, emitter, 0, v, _pitch, null, null);
            LibNezia.nezia_emitter_destroy(engine, emitter, 0);
        }

        /// <summary>停止。<c>AudioSource.Stop()</c> 互換。</summary>
        public unsafe void Stop()
        {
            if (HasLiveSource) StopInternal();
        }

        /// <summary>
        /// 複数のソースを 1 回の呼び出しで停止する（バルク停止）。
        /// 個別 <see cref="Stop"/> を N 回呼ぶと SPSC コマンドリングが詰まりやすいため、
        /// ステージ終端などで多数のボイスを止めるときに使う。内部では
        /// <c>nezia_source_stop_many</c> 経由で最大 32 ID／コマンドに束ねて enqueue される。
        ///
        /// <para>
        /// 全ボイスを止める用途なら <see cref="NeziaEngine.StopAll"/> の方が安価。
        /// コマンドリング満杯で一部しか enqueue できなかった場合、enqueue 成功分だけ
        /// ローカル状態を畳み、残りは <see cref="HasLiveSource"/> のまま戻る。呼び出し側は
        /// 戻り値で件数を確認し、未処理ぶんを次フレーム以降に再送する想定。
        /// </para>
        /// </summary>
        /// <returns>実際に停止リクエストを enqueue できたソース数。</returns>
        public static unsafe int StopMany(IReadOnlyList<NeziaAudioSource> sources)
        {
            if (sources == null || sources.Count == 0) return 0;

            // エンジン破棄後（Domain Reload / アプリ終了）はネイティブを叩かず、
            // 単発 Stop と同じくローカル状態だけ畳む。
            if (!NeziaEngine.IsInitialized)
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    var s = sources[i];
                    if (s != null && s.HasLiveSource) s.ClearLocalAfterStop();
                }
                return 0;
            }

            int n = sources.Count;
            var live = new NeziaAudioSource[n];
            var ids = new NeziaEntityId[n];
            int liveCount = 0;
            for (int i = 0; i < n; i++)
            {
                var s = sources[i];
                if (s == null || !s.HasLiveSource) continue;
                live[liveCount] = s;
                ids[liveCount] = s._spawnedSource;
                liveCount++;
            }
            if (liveCount == 0) return 0;

            nuint processed = 0;
            fixed (NeziaEntityId* ptr = ids)
            {
                var r = LibNezia.nezia_source_stop_many(
                    NeziaEngine.RequireHandle(), ptr, (nuint)liveCount, &processed);
                // QueueFull は部分成功（processed < liveCount）。それ以外の失敗は例外化。
                if (r != NeziaResult.Ok && r != NeziaResult.QueueFull)
                    NeziaException.ThrowIfError(r, "stop many sources");
            }

            int processedInt = (int)processed;
            for (int i = 0; i < processedInt; i++)
                live[i].ClearLocalAfterStop();
            return processedInt;
        }

        /// <summary>一時停止。<c>AudioSource.Pause()</c> 互換。</summary>
        public unsafe void Pause()
        {
            if (!HasLiveSource || _isPaused) return;
            var r = LibNezia.nezia_source_pause(NeziaEngine.RequireHandle(), _spawnedSource);
            NeziaException.ThrowIfError(r, "pause source");
            _isPaused = true;
        }

        /// <summary>再開。<c>AudioSource.UnPause()</c> 互換。</summary>
        public unsafe void UnPause()
        {
            if (!HasLiveSource || !_isPaused) return;
            var r = LibNezia.nezia_source_resume(NeziaEngine.RequireHandle(), _spawnedSource);
            NeziaException.ThrowIfError(r, "resume source");
            _isPaused = false;
        }

        /// <summary>
        /// 現在再生中のソースにエフェクトを追加する。再生中でない場合は <see cref="InvalidOperationException"/>。
        /// ソース despawn 時にエフェクトもまとめて解放されるため、明示 <see cref="NeziaEffect.Remove"/>
        /// は通常不要。
        /// </summary>
        public unsafe NeziaEffect AddEffect(NeziaEffectKind kind, NeziaEffectPosition position = NeziaEffectPosition.Post)
        {
            if (!HasLiveSource)
                throw new InvalidOperationException("[Nezia] AddEffect requires the source to be playing.");
            var id = LibNezia.nezia_effect_add(
                NeziaEngine.RequireHandle(),
                Native.NeziaEffectTargetKind.Source, _spawnedSource,
                (Native.NeziaEffectKind)(byte)kind,
                (Native.NeziaEffectPosition)(byte)position);
            return new NeziaEffect(id, kind);
        }

        /// <summary>
        /// 現在再生中のソースにカスタム距離減衰カーブを割り当てる。
        /// <c>NeziaAttenuationCurve.Invalid</c> を渡すとカーブを外す（silent fallback）。
        /// </summary>
        public unsafe void SetAttenuationCurve(NeziaAttenuationCurve curve)
        {
            if (!HasLiveSource)
                throw new InvalidOperationException("[Nezia] SetAttenuationCurve requires the source to be playing.");
            var r = LibNezia.nezia_source_set_attenuation_curve(
                NeziaEngine.RequireHandle(), _spawnedSource, curve.Id);
            NeziaException.ThrowIfError(r, "source set attenuation curve");
        }

        /// <summary>位置指定で sound asset を 1 回再生する。<c>AudioSource.PlayClipAtPoint</c> 互換。</summary>
        public static void PlayClipAtPoint(NeziaSoundAsset sound, Vector3 position, float volume = 1f)
        {
            if (sound == null) return;
            var go = new GameObject("[Nezia OneShot]");
            go.transform.position = position;
            var src = go.AddComponent<NeziaAudioSource>();
            src._sound = sound;
            src._volume = volume;
            src._spatialBlend = 1f;
            src._playOnAwake = false;
            src._destroyOnFinish = true;
            src.Play();
        }

        // ─── Unity ライフサイクル ────────────────────────────────

        private bool _destroyOnFinish;

        private void Start()
        {
            // MixerAsset 優先、未設定 / 未解決なら BusMap に fallback。
            // _mixerAsset が未指定でも _outputBusName が入っていれば Project Settings の
            // default mixer を試す（NeziaSettings 経由）。
            if (!outputBus.IsValid && !string.IsNullOrEmpty(_outputBusName))
            {
                var asset = _mixerAsset != null ? _mixerAsset : NeziaSettings.Instance?.DefaultMixer;
                if (asset != null) outputBus = asset.Resolve(_outputBusName);
            }
            if (_busMap != null && _outputAudioMixerGroup != null && !outputBus.IsValid)
                outputBus = _busMap.Resolve(_outputAudioMixerGroup);

            if (_playOnAwake && _sound != null) Play();
        }

        // 位置 / 速度更新は NeziaSpatialUpdater が TransformAccessArray + Burst Job で
        // 一括処理するため、各 Source 側で LateUpdate を持たない（per-MB ディスパッチを排除）。

        private void OnEnable()
        {
            // Domain Reload 後など、非シリアライズフィールドが default(0,0) に戻るケースでも
            // 「ライブソース無し」を正しく表すよう、明示的に INVALID へリセット。
            _spawnedSource = InvalidEntityId;
            _isPlaying = false;
            _isPaused = false;
            _spatialIndex = -1;
            // ネイティブ側のエミッターはエンジン再生成 (Domain Reload 等) で無効になるので取り直す。
            _emitter = InvalidEmitterId;
            _ownsEmitter = false;
            _overrideSent = false;
            _overrideCurve = NeziaAttenuationCurve.Invalid;
            _overrideCurveAsset = null;
        }

        private void OnDisable()
        {
            Stop();
            ReleaseEmitter();
        }

        /// <summary>エミッターを取得する (未取得なら生成)。上限ならグローバルエミッター。</summary>
        private unsafe NeziaEmitterId EnsureEmitter(Nezia.Native.NeziaEngine* engine)
        {
            if (_emitter.index != uint.MaxValue) return _emitter;
            var e = LibNezia.nezia_emitter_create(engine);
            if (e.index != uint.MaxValue)
            {
                _emitter = e;
                _ownsEmitter = true;
                return e;
            }
            if (!s_warnedEmitterLimit)
            {
                s_warnedEmitterLimit = true;
                Debug.LogWarning(
                    "[Nezia] エミッター数の上限に達したため、位置なし (グローバルエミッター) で再生します。");
            }
            _emitter = LibNezia.nezia_engine_global_emitter(engine);
            _ownsEmitter = false;
            return _emitter;
        }

        /// <summary>エミッターを破棄する (鳴っている音は止める)。グローバルは破棄しない。</summary>
        private unsafe void ReleaseEmitter()
        {
            if (_ownsEmitter && NeziaEngine.IsInitialized)
                LibNezia.nezia_emitter_destroy(NeziaEngine.RequireHandle(), _emitter, 1);
            _emitter = InvalidEmitterId;
            _ownsEmitter = false;
            // 上書きはエミッターと一緒に消える。音は止めてあるのでカーブも破棄してよい。
            _overrideSent = false;
            DestroyOverrideCurve();
        }

        /// <summary>今の Transform をエミッターへ 1 回だけ書く (spawn 直前の初期位置用)。</summary>
        private unsafe void WriteTransformNow(Nezia.Native.NeziaEngine* engine)
        {
            var p = transform.position;
            var f = transform.forward;
            var t = new NeziaEmitterTransform
            {
                emitter = _emitter,
                position = new NeziaVec3 { x = p.x, y = p.y, z = p.z },
                velocity = new NeziaVec3 { x = 0f, y = 0f, z = 0f },
                forward = new NeziaVec3 { x = f.x, y = f.y, z = f.z },
            };
            LibNezia.nezia_emitter_batch_set_transforms(engine, &t, 1);
        }

        // ─── 内部 ────────────────────────────────────────────────

        private unsafe void StopInternal()
        {
            // エンジン破棄後（Domain Reload / アプリ終了 / シーン破棄）に OnDisable→Stop が
            // 走るケースがある。ネイティブはもう存在しないので例外化せず、ローカル状態だけ畳む。
            if (NeziaEngine.IsInitialized)
            {
                var r = LibNezia.nezia_source_stop(NeziaEngine.RequireHandle(), _spawnedSource);
                // InvalidHandle は既に自然終了済みのケース。例外化しない。
                if (r != NeziaResult.Ok && r != NeziaResult.InvalidHandle)
                    NeziaException.ThrowIfError(r, "stop source");
            }
            ClearLocalAfterStop();
        }

        // 明示 Stop の事後処理。ネイティブ側は呼び出し済み前提で、
        // ローカル状態を畳んで finish token / live curve / spatial 登録を解放する。
        // 明示 Stop の場合は SourceFinished が発火しないため finish token はここで Free。
        private void ClearLocalAfterStop()
        {
            _spawnedSource = InvalidEntityId;
            _isPlaying = false;
            _isPaused = false;
            UnregisterSpatial();
            FreeFinishToken();
        }

        private void UnregisterSpatial()
        {
            if (_spatialIndex < 0) return;
            NeziaSpatialUpdater.Unregister(_spatialIndex);
            _spatialIndex = -1;
        }

        // NeziaSpatialUpdater の swap-back で自分の index が変わった際の通知。
        internal void NotifySpatialIndexChanged(int newIndex) => _spatialIndex = newIndex;

        private void FreeFinishToken()
        {
            if (_finishToken == 0) return;
            GCHandle h = default;
            bool found;
            lock (s_finishTokensLock)
            {
                found = s_finishTokens.Remove(_finishToken, out h);
            }
            if (found && h.IsAllocated) h.Free();
            _finishToken = 0;
        }

        // ネイティブからのコールバック用デリゲート。Unity (Mono / IL2CPP) では
        // [UnmanagedCallersOnly] が利用不可のため、AOT-safe な MonoPInvokeCallback +
        // GetFunctionPointerForDelegate 経由で関数ポインタを得る。
        private delegate void NativeFinishCallback(IntPtr userData);

        private static readonly NativeFinishCallback s_finishCallback = OnNativeFinishedStatic;
        private static readonly IntPtr s_finishCallbackPtr =
            Marshal.GetFunctionPointerForDelegate(s_finishCallback);

        [MonoPInvokeCallback(typeof(NativeFinishCallback))]
        private static void OnNativeFinishedStatic(IntPtr userData)
        {
            long token = userData.ToInt64();
            GCHandle handle;
            bool found;
            lock (s_finishTokensLock)
            {
                found = s_finishTokens.Remove(token, out handle);
            }
            // 既に Stop 済み or stale event (GCHandle slot 再利用後の遅延発火) は silent return。
            if (!found) return;
            try
            {
                if (handle.Target is NeziaAudioSource src) src.OnNaturallyFinished();
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        }

        private void OnNaturallyFinished()
        {
            // 既に Stop 済みのときは何もしない（Stop 経由で token は辞書から remove 済み）。
            if (!HasLiveSource) return;
            _spawnedSource = InvalidEntityId;
            _isPlaying = false;
            _isPaused = false;
            // token は呼び出し元 (OnNativeFinishedStatic) が辞書から remove 済み。
            _finishToken = 0;
            UnregisterSpatial();

            if (_destroyOnFinish && this != null) Destroy(gameObject);
        }

        // 位置 / 速度 / 向きは NeziaSpatialUpdater 側の Job で Transform から直接読み、
        // エミッターへまとめて書く。Spawn 直後の初回登録のみここで行う。
        private void PushPosition()
        {
            if (!HasLiveSource) return;
            if (!_ownsEmitter) return; // グローバルエミッターは位置を持たない
            if (_spatialIndex >= 0) return; // 二重登録防止
            _spatialIndex = NeziaSpatialUpdater.Register(this, transform, _emitter);
        }
    }
}
