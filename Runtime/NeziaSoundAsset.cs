using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nezia.Unity
{
    /// <summary>
    /// 「鳴らす対象」を表す抽象アセット基底。
    ///
    /// <para>
    /// <see cref="NeziaAudioClip"/>（単一バッファ再生）と
    /// <see cref="NeziaRandomContainer"/>（ランダム選択再生）を統一的に扱うための基底型。
    /// <see cref="NeziaAudioSource"/> は具体型を意識せずこの型のフィールドだけを持つ。
    /// </para>
    ///
    /// <para>
    /// Wwise / FMOD / CRI ADX における「Sound 抽象 (Single + Container)」と同じ責務を持つ。
    /// <see cref="NeziaSwitchContainer"/> / <see cref="NeziaSequenceContainer"/> は子の設定で鳴らすので、
    /// この基底の音響設定を使わない (<see cref="NeziaNestingContainer"/>)。
    /// </para>
    ///
    /// <para>
    /// IP-4 (Clip-centric authoring) からは「鳴り方を Asset が所有する」モデルに移行し、
    /// 音響デフォルト（volume/pitch/loop/出力バス/spatial 一式/attenuation/doppler/cone/priority）を
    /// この基底に持たせる。<see cref="NeziaAudioSource"/> 側は <c>UseClipDefaults=true</c> のとき
    /// これらの値に委譲し、Source 自身の volume/pitch は Clip 値への scale として扱う。
    /// 旧来挙動が必要な場合は Source 側で <c>UseClipDefaults=false</c> に切り替える。
    /// </para>
    /// </summary>
    public abstract class NeziaSoundAsset : ScriptableObject, INeziaNamedAsset, INeziaRegisteredAsset
    {
        // ─── 名前 (論理 ID) ──────────────────────────────────────

        [Header("Identity")]
        [SerializeField,
         Tooltip("NeziaEngine.PostEvent(\"名前\") で呼ぶときの名前。空ならアセット名。大文字小文字は区別しない。")]
        internal string _logicalName;

        /// <summary>
        /// 名前で呼ぶときの名前。未設定ならアセット名。null か空を設定するとアセット名に戻る。
        /// </summary>
        public string LogicalName
        {
            get => string.IsNullOrEmpty(_logicalName) ? name : _logicalName;
            set
            {
                _logicalName = value;
                InvalidateRegistration();
                NeziaNames.Add(this); // 未登録でも、新しい名前で載せ直す
            }
        }

        bool INeziaNamedAsset.HasExplicitLogicalName => !string.IsNullOrEmpty(_logicalName);
        uint? INeziaNamedAsset.PendingNameKey { get; set; }
        unsafe void INeziaNamedAsset.RegisterNative()
            => TryGetSounds(NeziaEngine.RequireHandle(), out _, out _);

        /// <summary>このサウンドを参照している Event と Container (登録し直すときに一緒に登録し直させる)。</summary>
        internal NeziaDependents Dependents { get; } = new();

        // ─── 音響デフォルト（IP-4 Clip-centric） ─────────────────

        [Header("Acoustic Defaults")]
        [SerializeField, Range(0f, 1f),
         Tooltip("基準音量。Source.volume はこれへの乗算 (scale) として効く (UseClipDefaults=true 時)。")]
        private float _volume = 1f;

        [SerializeField, Range(-3f, 3f),
         Tooltip("基準ピッチ。Source.pitch はこれへの乗算 (scale) として効く (UseClipDefaults=true 時)。")]
        private float _pitch = 1f;

        [SerializeField,
         Tooltip("ループ再生。UseClipDefaults=true の Source からは Clip 値が採用される。")]
        private bool _loop;

        [Header("Routing")]
        [SerializeField,
         Tooltip("出力先 Mixer Asset。Bus は名前で参照する。")]
        private NeziaMixerAsset _outputMixerAsset;

        [SerializeField,
         Tooltip("出力先バス論理名。空文字なら Source 側 / Master へフォールバック。")]
        private string _outputBusName;

        [Header("Spatial")]
        [SerializeField, Range(0f, 1f),
         Tooltip("0=2D / 1=3D。0 のとき以下の距離・Doppler 設定は無効。")]
        private float _spatialBlend;

        [SerializeField, Tooltip("距離減衰の最小距離。")]
        private float _minDistance = 1f;

        [SerializeField, Tooltip("距離減衰の最大距離。")]
        private float _maxDistance = 500f;

        [SerializeField, Tooltip("距離減衰モデル。AttenuationCurve 設定時はそちらが優先。")]
        private NeziaRolloffMode _rolloffMode = NeziaRolloffMode.InverseDistance;

        [SerializeField, Tooltip("カスタム距離減衰カーブ。未設定なら RolloffMode が使われる。")]
        private NeziaAttenuationCurveAsset _attenuationCurve;

        [SerializeField, Range(0f, 5f), Tooltip("Doppler 効果の強度。")]
        private float _dopplerLevel = 1f;

        [SerializeField, Tooltip("サウンドコーン (向きのある音)。前方では普通に、後ろでは小さく、こもって聞こえる。")]
        private NeziaCone _cone = NeziaCone.Default;

        [Header("Voice")]
        [SerializeField, Range(0, 255),
         Tooltip("再生優先度。0=最高、255=最低 (Unity AudioSource 互換)。")]
        private int _priority = 128;

        // ─── Effect chain（Clip 起点エフェクト） ─────────────────
        //
        // Clip の雛形としてネイティブに登録され、発音のたびにサウンドスレッドがボイスへ挿す
        // (ボイスの終了で自動的に回収される)。ボイスに挿せるのは LowPass / HighPass で最大 4 段。

        [SerializeReference,
         Tooltip("再生時に source へ挿入するエフェクトチェーン。宣言順に追加される。")]
        private List<SourceEffect> _effects = new();

        // ─── Aux Send 配線（User-Defined Aux Sends） ─────────────
        //
        // Wwise / FMOD の per-event aux send 互換。同じ Reverb Bus を共有しつつ
        // 音ごとに reverb 量を独立に持たせるのに使う（bus→bus send との対比）。
        // 送り先バスは MixerAsset 経由で名前解決する。

        [SerializeField,
         Tooltip("再生時に張られる Aux Send。送り先は MixerAsset 内のバス名で指定する。")]
        private List<SourceSend> _sends = new();

        // ─── ゲームパラメータ ────────────────────────────────────

        [SerializeField,
         Tooltip("ゲームパラメータで、鳴っている間の音量・ピッチ・こもりを動かす (4 件まで)。" +
                 "UseClipDefaults=false の Source では効かない。")]
        private List<NeziaSoundParameter> _parameters = new();

        // ─── 公開アクセサ ────────────────────────────────────────

        /// <summary>このアセットの長さ（秒）。Container 等は 0 を返してよい。</summary>
        public virtual float Length => 0f;

        /// <summary>サンプルレート (Hz)。0 のときは <c>NeziaAudioSource.time</c> 計算で 44100 が代用される。</summary>
        public virtual int SampleRate => 0;

        /// <summary>音響設定の代表。自分の設定を持たない Container は最初の子を返す。</summary>
        internal virtual NeziaSoundAsset Representative => this;

        /// <summary>3D で鳴ることがあるか。</summary>
        internal virtual bool IsSpatial => _spatialBlend > 0f;

        private protected void SetLoop(bool loop) => _loop = loop;

        /// <summary>基準音量 (0.0〜1.0)。</summary>
        public float Volume => _volume;

        /// <summary>基準ピッチ。</summary>
        public float Pitch => _pitch;

        /// <summary>ループ再生（Asset 側既定）。</summary>
        public bool Loop => _loop;

        /// <summary>出力先 <see cref="NeziaMixerAsset"/>。</summary>
        public NeziaMixerAsset OutputMixerAsset => _outputMixerAsset;

        /// <summary>出力先バス論理名。</summary>
        public string OutputBusName => _outputBusName;

        /// <summary>2D/3D ブレンド。0=2D, 1=3D。</summary>
        public float SpatialBlend => _spatialBlend;

        /// <summary>距離減衰の最小距離。</summary>
        public float MinDistance => _minDistance;

        /// <summary>距離減衰の最大距離。</summary>
        public float MaxDistance => _maxDistance;

        /// <summary>距離減衰モデル。</summary>
        public NeziaRolloffMode RolloffMode => _rolloffMode;

        /// <summary>カスタム距離減衰カーブアセット。</summary>
        public NeziaAttenuationCurveAsset AttenuationCurve => _attenuationCurve;

        /// <summary>Doppler 効果の強度。</summary>
        public float DopplerLevel => _dopplerLevel;

        /// <summary>サウンドコーン。</summary>
        public NeziaCone Cone => _cone;

        /// <summary>再生優先度（Unity 表現: 0=最高, 255=最低）。</summary>
        public int Priority => _priority;

        /// <summary>Clip 起点エフェクトチェーン宣言の読み取り専用ビュー。</summary>
        public IReadOnlyList<SourceEffect> Effects => _effects;

        // (Editor 専用) Inspector から編集するための accessor。
        internal List<SourceEffect> EditableEffects => _effects;

        /// <summary>Aux Send 宣言の読み取り専用ビュー。</summary>
        public IReadOnlyList<SourceSend> Sends => _sends;

        /// <summary>ゲームパラメータのつなぎの読み取り専用ビュー。</summary>
        public IReadOnlyList<NeziaSoundParameter> Parameters => _parameters;

        // ─── Effect / Send 宣言型（nested） ───────────────────────
        //
        // NeziaMixerAsset.BusEffect とほぼ同じ shape を持つが、source 起点 vs bus 起点で
        // 物理的な targetKind が異なるため別系統で保持する。共通化は将来 PR で検討。

        /// <summary>
        /// この sound の再生時に source へ挿入されるエフェクト宣言ベース型。
        /// <c>[SerializeReference]</c> で多態シリアライズされる。
        /// </summary>
        [Serializable]
        public abstract class SourceEffect
        {
            [Tooltip("ボイスのエフェクトは発音直後のモノラル信号 (3D 処理の前) に掛かる。" +
                     "Pre / Post のどちらを指定しても同じ位置に入る。")]
            public NeziaEffectPosition position = NeziaEffectPosition.Post;

            [Tooltip("false なら挿入しない (素通し)。")]
            public bool enabled = true;

#if UNITY_EDITOR
            // (Editor 専用) 意図マクロで作ったときの控え。同じマクロのエフェクトは同じものを指す。
            [SerializeReference, HideInInspector] internal NeziaMacroMemo macro;
#endif

            public abstract NeziaEffectKind Kind { get; }

            /// <summary>
            /// Clip の雛形 (ネイティブ) に変換する。ボイスに挿せない種類 (Reverb / Compressor は
            /// バス専用。Aux バスへの Send で使う) は <c>false</c>。
            /// </summary>
            internal abstract bool TryToNative(out NeziaClipEffect native);
        }

        // NeziaClipEffect.kind の値 (FFI の NEZIA_CLIP_EFFECT_*)。
        internal const byte ClipEffectLpf = 0;
        internal const byte ClipEffectHpf = 1;

        [Serializable]
        public sealed class LowPass : SourceEffect
        {
            [Range(20f, 20000f)] public float cutoff = 1000f;
            [Range(0.1f, 10f)] public float q = 0.7071f;
            public override NeziaEffectKind Kind => NeziaEffectKind.LowPass;
            internal override bool TryToNative(out NeziaClipEffect native)
            {
                native = new NeziaClipEffect { kind = ClipEffectLpf, p0 = cutoff, p1 = q };
                return true;
            }
        }

        [Serializable]
        public sealed class HighPass : SourceEffect
        {
            [Range(20f, 20000f)] public float cutoff = 200f;
            [Range(0.1f, 10f)] public float q = 0.7071f;
            public override NeziaEffectKind Kind => NeziaEffectKind.HighPass;
            internal override bool TryToNative(out NeziaClipEffect native)
            {
                native = new NeziaClipEffect { kind = ClipEffectHpf, p0 = cutoff, p1 = q };
                return true;
            }
        }

        [Serializable]
        public sealed class Reverb : SourceEffect
        {
            [Range(0f, 1f)] public float roomSize = 0.5f;
            [Range(0f, 1f)] public float damping = 0.5f;
            [Range(0f, 1f)] public float wet = 0.33f;
            [Range(0f, 1f)] public float dry = 0.7f;
            [Range(0f, 1f)] public float width = 1f;
            public override NeziaEffectKind Kind => NeziaEffectKind.Reverb;
            internal override bool TryToNative(out NeziaClipEffect native)
            {
                native = default;
                return false;
            }
        }

        [Serializable]
        public sealed class Compressor : SourceEffect
        {
            public float thresholdDb = -20f;
            public float ratio = 4f;
            public float attackMs = 10f;
            public float releaseMs = 100f;
            public float kneeDb = 6f;
            public float makeupDb = 0f;
            public override NeziaEffectKind Kind => NeziaEffectKind.Compressor;
            internal override bool TryToNative(out NeziaClipEffect native)
            {
                native = default;
                return false;
            }
        }

        /// <summary>
        /// Aux Send 1 本の宣言。<see cref="target"/> = <see cref="NeziaMixerAsset.SendTargetKind.Bus"/>
        /// なら通常の source→bus、<see cref="NeziaMixerAsset.SendTargetKind.CompressorSidechain"/> なら
        /// <see cref="targetBus"/> に挿入された <see cref="targetEffectIndex"/> 番目の Compressor の
        /// sidechain 入力へ流す。
        /// </summary>
        [Serializable]
        public sealed class SourceSend
        {
            [Tooltip("送り先 Mixer Asset。空なら SoundAsset の OutputMixerAsset が使われる。")]
            public NeziaMixerAsset mixerAsset;

            [Tooltip("送り先バス名。Mixer Asset 内で解決される。")]
            public string targetBus;

            [Tooltip("Bus = 通常の source→bus / CompressorSidechain = 同バスの Compressor へ送る。")]
            public NeziaMixerAsset.SendTargetKind target = NeziaMixerAsset.SendTargetKind.Bus;

            [Tooltip("CompressorSidechain 時に参照される、targetBus のエフェクトチェーン上のインデックス。")]
            public int targetEffectIndex;

            [Tooltip("Pre = フェーダー前 / Post = フェーダー後。")]
            public NeziaSendPosition position = NeziaSendPosition.Post;

            [Range(0f, 4f), Tooltip("Send ゲイン。1.0 = 0dB。")]
            public float gain = 1f;
        }

        // ─── ネイティブ登録 (サウンドオブジェクト) ─────────────────
        //
        // 鳴り方 (音量・ピッチ・ループ・バス・3D・エフェクト / Send) はネイティブの Clip として
        // 登録し、再生は「どのエミッターで、どの Clip を鳴らすか」だけを送る。最初の再生で登録し、
        // 値が変わったとき (OnValidate) / エンジンが作り直されたときに登録し直す。
        //
        // 1 アセットにつき 2 通りを登録する:
        // - main: このアセットの既定値 (Clip-centric。NeziaAudioSource.useClipDefaults = true)
        // - raw : 音量 1・ピッチ 1・マスター・2D・雛形なし。互換モード (useClipDefaults = false) 用で、
        //         Source の値をすべてエミッターの上書きと再生の倍率で渡すと、Source の値がそのまま
        //         最終値になる (AudioSource のドロップイン互換)。

        private NeziaSoundId _mainSound;
        private NeziaSoundId _rawSound;
        private bool _registered;
        private bool _registering;
#if UNITY_EDITOR
        private int _registeredGeneration;
#endif
        // ネイティブに作ったもの。
        private protected readonly SoundHandles _handles = new();
        private static bool s_warnedVoiceEffect;

        private protected sealed class SoundHandles : NeziaAssetHandles
        {
            /// <summary>登録した全サウンド (Container の子を含む)。登録の解除に使う。</summary>
            internal readonly List<NeziaSoundId> Sounds = new();
            /// <summary>main の登録に使ったカスタム減衰カーブ。登録を解除するまで保持する。</summary>
            internal NeziaAttenuationCurve Curve = NeziaAttenuationCurve.Invalid;
            /// <summary>読み込んだ音声 (<see cref="NeziaAudioClip"/> だけが使う)。</summary>
            internal NeziaBuffer Buffer = NeziaBuffer.Invalid;

            internal unsafe void Unregister(Nezia.Native.NeziaEngine* engine)
            {
                for (int i = 0; i < Sounds.Count; i++)
                    LibNezia.nezia_sound_unregister(engine, Sounds[i]);
                Sounds.Clear();
                var curve = Curve;
                Curve = NeziaAttenuationCurve.Invalid;
                if (curve.IsValid) curve.Destroy();
            }

            internal override unsafe void Release()
            {
                // 登録はバッファを参照するので、バッファより先に解除する。
                try { Unregister(NeziaEngine.RequireHandle()); }
                finally
                {
                    if (Buffer.IsValid) Buffer.Unload();
                    Buffer = NeziaBuffer.Invalid;
                }
            }
        }

        internal static readonly NeziaSoundId InvalidSoundId =
            new NeziaSoundId { index = uint.MaxValue, generation = 0 };

        /// <summary>
        /// 最初の再生でゲームが止まらないように、先に読み込んでおく。Container なら、子の音声もすべて読む。
        ///
        /// <para>
        /// 時間のかかる音声 (<see cref="NeziaAudioClip.CreateFromBytes"/> と、圧縮しない設定で import したもの) は
        /// NEZIA のロード用スレッドで読む。import した圧縮済みの音は、フレームごとに少しずつ読む。
        /// 終わる前に鳴らすと、読み終わるまで待ってから鳴る。
        /// </para>
        /// </summary>
        /// <returns>
        /// すべて読めて、鳴らせる状態になったら <c>true</c>。途中でこのアセットや子が破棄されるか、エンジンが
        /// 終了すると <see cref="OperationCanceledException"/>。
        /// </returns>
        public Awaitable<bool> LoadAsync()
        {
            var clips = new List<NeziaAudioClip>();
            CollectClips(new HashSet<Object>(), clips);
            return FinishLoading(NeziaLoad.Begin(clips));
        }

        private async Awaitable<bool> FinishLoading(List<Awaitable<NeziaBuffer>> loads)
        {
            bool ok = await NeziaLoad.WhenAll(loads);
            if (this == null) throw new OperationCanceledException();
            return Register() && ok;
        }

        private unsafe bool Register() => TryGetSounds(NeziaEngine.RequireHandle(), out _, out _);

        /// <summary>鳴らすのに要るクリップを <paramref name="clips"/> に足す。<paramref name="seen"/> はたどったもの。</summary>
        internal abstract void CollectClips(HashSet<Object> seen, List<NeziaAudioClip> clips);

        /// <summary>
        /// 登録済みのサウンドを返す (未登録なら登録する)。失敗時は <c>false</c>。
        /// </summary>
        internal unsafe bool TryGetSounds(
            Nezia.Native.NeziaEngine* engine, out NeziaSoundId main, out NeziaSoundId raw)
        {
#if UNITY_EDITOR
            // 世代不一致 = 旧エンジンに登録した ID。旧エンジンは free 済みなので解除は呼ばない。
            if (_registered && _registeredGeneration != NeziaEngine.Generation)
                ForgetRegistration();
#endif
            if (!_registered)
            {
                if (_registering)
                {
                    Debug.LogWarning($"[Nezia] {name}: Container が自分自身を (間接的に) 含んでいます。", this);
                    main = raw = InvalidSoundId;
                    return false;
                }
                _handles.Sounds.Clear();
                NeziaAssetWatch.Watch(this, _handles);
                _registering = true;
                try { _registered = RegisterSounds(engine, _handles.Sounds, out _mainSound, out _rawSound); }
                finally { _registering = false; }
#if UNITY_EDITOR
                _registeredGeneration = NeziaEngine.Generation;
#endif
                if (!_registered)
                {
                    _handles.Unregister(engine);
                    Debug.LogWarning($"[Nezia] {name}: サウンドを登録できませんでした。", this);
                }
                else
                {
                    NeziaNames.OnRegistered(
                        engine, this, NeziaNames.KindSound, _mainSound.index, _mainSound.generation);
                }
            }
            main = _mainSound;
            raw = _rawSound;
            return _registered;
        }

        /// <summary>
        /// ネイティブにサウンドを登録する。登録したものはすべて <paramref name="owned"/> に足す
        /// (失敗時に呼出側が解除する)。
        /// </summary>
        private protected abstract unsafe bool RegisterSounds(
            Nezia.Native.NeziaEngine* engine, List<NeziaSoundId> owned,
            out NeziaSoundId main, out NeziaSoundId raw);

        /// <summary>
        /// 子の登録を取得する。失敗しても依存は張る (子を直したときに、この Container を登録し直すため)。
        /// </summary>
        private protected unsafe bool TryGetChild(
            Nezia.Native.NeziaEngine* engine, NeziaSoundAsset child, string label,
            out NeziaSoundId main, out NeziaSoundId raw)
        {
            main = raw = InvalidSoundId;
            if (child != null)
            {
                child.Dependents.Add(this);
                if (child.TryGetSounds(engine, out main, out raw)) return true;
            }
            Debug.LogWarning($"[Nezia] {name}: {label} のサウンドが未設定または無効なため、飛ばします。", this);
            return false;
        }

        /// <summary>
        /// 登録を解除する (鳴っている音には影響しない)。次の再生で登録し直す。
        /// 値を変えたとき・アセットを破棄するときに呼ぶ。
        /// </summary>
        internal unsafe void InvalidateRegistration()
        {
            Dependents.InvalidateAll();
            if (!_registered && !_handles.Curve.IsValid && _handles.Sounds.Count == 0) return;
            bool sameEngine = NeziaEngine.IsInitialized;
#if UNITY_EDITOR
            sameEngine &= _registeredGeneration == NeziaEngine.Generation;
#endif
            if (sameEngine)
            {
                try { _handles.Unregister(NeziaEngine.RequireHandle()); }
                catch { /* shutdown 順序によっては無視 */ }
            }
            ForgetRegistration();
        }

        void INeziaRegisteredAsset.InvalidateRegistration() => InvalidateRegistration();

        private WeakReference<INeziaRegisteredAsset> _weakSelf;
        WeakReference<INeziaRegisteredAsset> INeziaRegisteredAsset.WeakSelf => _weakSelf ??= new(this);

        private protected void ForgetRegistration()
        {
            _registered = false;
            _mainSound = InvalidSoundId;
            _rawSound = InvalidSoundId;
            _handles.Sounds.Clear();
            _handles.Curve = NeziaAttenuationCurve.Invalid;
            NeziaNames.Add(this); // 名前で呼ばれたら登録し直す
        }

        /// <summary>main の登録に使ったカーブ (Source 側の上書きで Clip のカーブを使うとき用)。</summary>
        internal NeziaAttenuationCurve RegisteredCurve => _handles.Curve;

        // Inspector で値を変えたら登録し直す (鳴っている音はそのまま)。
        protected virtual void OnValidate()
        {
            InvalidateRegistration();
            NeziaNames.Add(this); // 未登録でも、名前の変更を反映する
        }

        /// <summary>エフェクト / Send の雛形の範囲 (登録時に渡す配列の添字)。</summary>
        private protected struct ChainRange
        {
            public int EffectStart;
            public int SendStart;
            public int ParamStart;
            public byte EffectCount;
            public byte SendCount;
            public byte ParamCount;
        }

        /// <summary>
        /// このアセットの雛形を配列の末尾に足し、その範囲を返す。カスタムカーブもここで確保する。
        /// 同じアセットから複数の Clip を作る (Container の子) 場合は、範囲を共有してよい。
        /// </summary>
        private protected unsafe ChainRange AppendChain(
            Nezia.Native.NeziaEngine* engine,
            List<NeziaClipEffect> effects, List<NeziaClipSend> sends, List<NeziaClipGameParam> parameters)
        {
            var r = new ChainRange
            {
                EffectStart = effects.Count,
                SendStart = sends.Count,
                ParamStart = parameters.Count,
            };
            r.EffectCount = AppendEffects(effects);
            r.SendCount = AppendSends(sends);
            r.ParamCount = AppendParameters(engine, parameters);
            if (_attenuationCurve != null && !_handles.Curve.IsValid)
                _handles.Curve = _attenuationCurve.ToNative();
            return r;
        }

        /// <summary>互換モード用の素の Clip 定義 (音量 1・ピッチ 1・マスター・2D・雛形なし)。</summary>
        private protected static NeziaClipParams RawClipParams(NeziaBufferId buffer) => new NeziaClipParams
        {
            buffer = buffer,
            volume = 1f,
            pitch = 1f,
            priority = 128,
            model = NeziaAttenuationModel.None,
            min_distance = 1f,
            max_distance = 500f,
            rolloff = 1f,
            doppler_level = 1f,
            curve = new NeziaAttenuationCurveId { index = uint.MaxValue, generation = 0 },
        };

        /// <summary>このアセットの既定値による Clip 定義。<see cref="AppendChain"/> の後に呼ぶ。</summary>
        private protected NeziaClipParams MainClipParams(NeziaBufferId buffer, ChainRange chain)
        {
            var p = RawClipParams(buffer);
            p.volume = _volume;
            p.pitch = _pitch;
            p.looping = _loop ? (byte)1 : (byte)0;
            p.priority = ToNativePriority(_priority);
            var bus = ResolveOutputBus();
            if (bus.IsValid)
            {
                p.has_output_bus = 1;
                p.output_bus = bus.Id;
            }
            if (_spatialBlend > 0f)
            {
                p.spatial = 1;
                // カーブがあればそれで減衰する (RolloffMode より優先)。
                p.model = _handles.Curve.IsValid ? NeziaAttenuationModel.Custom : _rolloffMode.ToNative();
                p.min_distance = _minDistance;
                p.max_distance = _maxDistance;
                p.doppler_level = _dopplerLevel;
                if (_handles.Curve.IsValid) p.curve = _handles.Curve.Id;
                if (_cone.enabled)
                {
                    p.has_cone = 1;
                    p.cone_inner_angle = _cone.innerAngle;
                    p.cone_outer_angle = _cone.outerAngle;
                    p.cone_outer_gain = _cone.outerVolume;
                    p.cone_outer_lpf = _cone.outerMuffle;
                }
            }
            p.effect_start = (uint)chain.EffectStart;
            p.effect_count = chain.EffectCount;
            p.send_start = (uint)chain.SendStart;
            p.send_count = chain.SendCount;
            p.param_start = (uint)chain.ParamStart;
            p.param_count = chain.ParamCount;
            return p;
        }

        private byte AppendEffects(List<NeziaClipEffect> effects)
        {
            byte n = 0;
            if (_effects == null) return 0;
            for (int i = 0; i < _effects.Count && n < MaxClipEffects; i++)
            {
                var spec = _effects[i];
                if (spec == null || !spec.enabled) continue;
                if (!spec.TryToNative(out var native))
                {
                    if (!s_warnedVoiceEffect)
                    {
                        s_warnedVoiceEffect = true;
                        Debug.LogWarning(
                            $"[Nezia] {name}: {spec.Kind} はボイスに挿せません (バス専用)。" +
                            "Aux バスに挿して Send で送ってください。", this);
                    }
                    continue;
                }
                effects.Add(native);
                n++;
            }
            return n;
        }

        private byte AppendSends(List<NeziaClipSend> sends)
        {
            // 送り先 Mixer Asset は per-send 設定があればそれ、無ければ outputMixerAsset を使う。
            // 解決失敗 (asset null / バス未存在 / 不正な sidechain target) は省く。
            byte n = 0;
            if (_sends == null) return 0;
            for (int i = 0; i < _sends.Count && n < MaxClipSends; i++)
            {
                var spec = _sends[i];
                if (spec == null || string.IsNullOrEmpty(spec.targetBus)) continue;
                var asset = spec.mixerAsset != null ? spec.mixerAsset : _outputMixerAsset;
                if (asset == null) continue;
                var dstBus = asset.Resolve(spec.targetBus);
                if (!dstBus.IsValid) continue;

                var native = new NeziaClipSend
                {
                    gain = spec.gain,
                    position = (byte)spec.position,
                };
                if (spec.target == NeziaMixerAsset.SendTargetKind.CompressorSidechain)
                {
                    var fx = asset.ResolveEffect(spec.targetBus, spec.targetEffectIndex);
                    if (!fx.IsValid || fx.Kind != NeziaEffectKind.Compressor) continue;
                    native.target = fx.Id;
                    native.target_kind = ClipSendToCompressorSidechain;
                }
                else
                {
                    native.target = dstBus.Id;
                    native.target_kind = ClipSendToBus;
                }
                sends.Add(native);
                n++;
            }
            return n;
        }

        private unsafe byte AppendParameters(
            Nezia.Native.NeziaEngine* engine, List<NeziaClipGameParam> parameters)
        {
            byte n = 0;
            if (_parameters == null) return 0;
            foreach (var spec in _parameters)
            {
                if (spec == null || spec.parameter == null) continue;
                spec.parameter.Dependents.Add(this); // 失敗しても張る (直したときに登録し直すため)
                if (n == MaxClipParameters)
                {
                    Debug.LogWarning(
                        $"[Nezia] {name}: Parameters は {MaxClipParameters} 件までです (残りは使いません)。", this);
                    break;
                }
                if (!spec.parameter.TryGetNative(engine, out var id)
                    || !NeziaParameterCurves.TryCreate(
                        engine, spec.parameter, (uint)spec.target, spec.curve, out var curve)) continue;
                parameters.Add(new NeziaClipGameParam { param = id, curve = curve });
                n++;
            }
            return n;
        }

        /// <summary>
        /// Clip 定義をまとめて登録する (ネイティブの定義表の差し替えは 1 回)。
        /// 失敗した要素は INVALID。<paramref name="parameters"/> のカーブはここで破棄する
        /// (登録した Clip と鳴っている音が使い終わってから解放される)。
        /// </summary>
        private protected static unsafe NeziaSoundId[] RegisterClips(
            Nezia.Native.NeziaEngine* engine,
            NeziaClipParams[] clips,
            List<NeziaClipEffect> effects,
            List<NeziaClipSend> sends,
            List<NeziaClipGameParam> parameters)
        {
            var ids = new NeziaSoundId[clips.Length];
            var fx = effects.ToArray();
            var sd = sends.ToArray();
            var pm = parameters.ToArray();
            fixed (NeziaClipParams* pc = clips)
            fixed (NeziaSoundId* pi = ids)
            fixed (NeziaClipEffect* pe = fx)
            fixed (NeziaClipSend* ps = sd)
            fixed (NeziaClipGameParam* pp = pm)
            {
                LibNezia.nezia_sound_register_clips(
                    engine, pc, pi, (nuint)clips.Length,
                    pe, (nuint)fx.Length, ps, (nuint)sd.Length, pp, (nuint)pm.Length);
            }
            foreach (var p in pm) LibNezia.nezia_game_param_curve_destroy(engine, p.curve);
            return ids;
        }

        internal static bool IsValidSound(NeziaSoundId id) => id.index != uint.MaxValue;

        // ネイティブの上限 (MAX_CLIP_EFFECTS / MAX_CLIP_SENDS / MAX_CLIP_PARAMS)。
        private const int MaxClipEffects = 4;
        private const int MaxClipSends = 4;
        private const int MaxClipParameters = 4;
        // NeziaClipSend.target_kind の値 (FFI の NEZIA_CLIP_SEND_TO_*)。
        private const byte ClipSendToBus = 0;
        private const byte ClipSendToCompressorSidechain = 1;

        /// <summary>
        /// Unity 表現の優先度 (0=最高 / 255=最低) → ネイティブ表現 (高い値=高優先) への変換。
        /// </summary>
        internal static byte ToNativePriority(int unityPriority)
            => (byte)(255 - Mathf.Clamp(unityPriority, 0, 255));

        /// <summary>
        /// この Asset の出力バスを <see cref="OutputMixerAsset"/> から解決する。
        /// 未設定または解決失敗時は <see cref="NeziaBus.Invalid"/>。
        /// </summary>
        public NeziaBus ResolveOutputBus()
        {
            if (string.IsNullOrEmpty(_outputBusName)) return NeziaBus.Invalid;
            // 明示指定 mixer が無ければ Project Settings の default mixer にフォールバックする。
            var asset = _outputMixerAsset != null ? _outputMixerAsset : NeziaSettings.Instance?.DefaultMixer;
            return asset != null ? asset.Resolve(_outputBusName) : NeziaBus.Invalid;
        }
    }

    /// <summary><see cref="NeziaEmitterOverride.mask"/> のビット (FFI の NEZIA_OVERRIDE_*)。</summary>
    internal static class NeziaEmitterOverrides
    {
        internal const byte OutputBus = 1 << 0;
        internal const byte Loop = 1 << 1;
        internal const byte Priority = 1 << 2;
        internal const byte Spatial = 1 << 3;
        internal const byte Doppler = 1 << 4;
        internal const byte Curve = 1 << 5;
    }
}
