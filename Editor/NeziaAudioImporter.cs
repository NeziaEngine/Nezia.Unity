using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Nezia.Native;
using Nezia.Unity;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Nezia.Unity.Editor
{
    /// <summary>
    /// <c>.wav .ogg .flac .mp3</c> を横取りして <see cref="NeziaAudioClip"/> として import する
    /// ScriptedImporter。Unity 標準 <c>AudioImporter</c> 経路を完全に置き換える。
    ///
    /// <para>
    /// CONCEPT.md レベル 2 の正規ルート: Inspector ドラッグ・Addressables・AssetBundle の
    /// すべてに乗り、Unity の再エンコードを通らない。圧縮する設定 (<see cref="NeziaAudioImportSettings"/>)
    /// なら、元のファイルの代わりに圧縮したデータ (NZAD) を入れる。
    /// </para>
    ///
    /// <para>
    /// <c>.wav .ogg .flac .mp3</c> は Unity ネイティブ <c>AudioImporter</c> の所有なので、
    /// <c>overrideExts</c> 自体は per-asset 上書き（右クリック → Reimport with → NeziaAudioImporter）
    /// 候補としての登録に留まる。デフォルト経路への昇格は <see cref="NeziaAudioImporterDefault"/>
    /// (<c>AssetPostprocessor</c>) が <c>AssetDatabase.SetImporterOverride&lt;NeziaAudioImporter&gt;</c>
    /// を自動適用することで実現する。
    /// </para>
    ///
    /// <para>
    /// 音量・出力バス・3D などの鳴り方は、この importer の設定 (.meta) として編集する。
    /// </para>
    ///
    /// <para>
    /// メタデータ（sample rate / channels / total frames）は <c>nezia_audio_peek_metadata</c>
    /// で先読みしてアセットに焼き込む。peek が失敗した場合は 0 のままにする
    /// （再生時に <c>nezia_buffer_load_from_memory</c> が改めて判別するので動作影響は無い）。
    /// </para>
    /// </summary>
    [ScriptedImporter(
        version: 4,
        exts: new string[0],
        overrideExts: new[] { "wav", "ogg", "flac", "mp3" })]
    public sealed class NeziaAudioImporter : ScriptedImporter
    {
        [SerializeField, Tooltip("NeziaEngine.PostEvent(\"名前\") で呼ぶときの名前。空ならファイル名 (拡張子なし)。")]
        internal string logicalName;

        // ─── 鳴り方 ──────────────────────────────────────────────
        //
        // import したアセットは読み取り専用なので、鳴り方はここ (.meta) に持ち、import のときに
        // アセットへ写す。NeziaSoundAsset と同じ名前・型・属性で並べる (ずれは
        // NeziaAudioImporterTests が検出する)。

        [Header("Acoustic Defaults")]
        [SerializeField, Range(0f, 1f),
         Tooltip("基準音量。Source.volume はこれへの乗算 (scale) として効く (UseClipDefaults=true 時)。")]
        internal float _volume = 1f;

        [SerializeField, Range(-3f, 3f),
         Tooltip("基準ピッチ。Source.pitch はこれへの乗算 (scale) として効く (UseClipDefaults=true 時)。")]
        internal float _pitch = 1f;

        [SerializeField,
         Tooltip("ループ再生。UseClipDefaults=true の Source からは Clip 値が採用される。")]
        internal bool _loop;

        [Header("Routing")]
        [SerializeField,
         Tooltip("出力先 Mixer Asset。Bus は名前で参照する。")]
        internal NeziaMixerAsset _outputMixerAsset;

        [SerializeField,
         Tooltip("出力先バス論理名。空文字なら Source 側 / Master へフォールバック。")]
        internal string _outputBusName;

        [Header("Spatial")]
        [SerializeField, Range(0f, 1f),
         Tooltip("0=2D / 1=3D。0 のとき以下の距離・Doppler 設定は無効。")]
        internal float _spatialBlend;

        [SerializeField, Tooltip("距離減衰の最小距離。")]
        internal float _minDistance = 1f;

        [SerializeField, Tooltip("距離減衰の最大距離。")]
        internal float _maxDistance = 500f;

        [SerializeField, Tooltip("距離減衰モデル。AttenuationCurve 設定時はそちらが優先。")]
        internal NeziaRolloffMode _rolloffMode = NeziaRolloffMode.InverseDistance;

        [SerializeField, Tooltip("カスタム距離減衰カーブ。未設定なら RolloffMode が使われる。")]
        internal NeziaAttenuationCurveAsset _attenuationCurve;

        [SerializeField, Range(0f, 5f), Tooltip("Doppler 効果の強度。")]
        internal float _dopplerLevel = 1f;

        [SerializeField, Tooltip("サウンドコーン (向きのある音)。前方では普通に、後ろでは小さく、こもって聞こえる。")]
        internal NeziaCone _cone = NeziaCone.Default;

        [Header("Voice")]
        [SerializeField, Range(0, 255),
         Tooltip("再生優先度。0=最高、255=最低 (Unity AudioSource 互換)。")]
        internal int _priority = 128;

        [SerializeReference,
         Tooltip("再生時に source へ挿入するエフェクトチェーン。宣言順に追加される。")]
        internal List<NeziaSoundAsset.SourceEffect> _effects = new();

        [SerializeField,
         Tooltip("再生時に張られる Aux Send。送り先は MixerAsset 内のバス名で指定する。")]
        internal List<NeziaSoundAsset.SourceSend> _sends = new();

        [SerializeField,
         Tooltip("ゲームパラメータで、鳴っている間の音量・ピッチ・こもりを動かす (4 件まで)。" +
                 "UseClipDefaults=false の Source では効かない。")]
        internal List<NeziaSoundParameter> _parameters = new();

        /// <summary>NeziaSoundAsset の鳴り方のフィールドと、対応するこのクラスのフィールド。</summary>
        internal static readonly (FieldInfo asset, FieldInfo importer)[] SettingFields =
            typeof(NeziaSoundAsset)
                .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(f => f.Name != nameof(NeziaSoundAsset._logicalName) &&
                            (f.IsDefined(typeof(SerializeField)) || f.IsDefined(typeof(SerializeReference))))
                .Select(f => (f, typeof(NeziaAudioImporter).GetField(f.Name, BindingFlags.Instance | BindingFlags.NonPublic)))
                .ToArray();

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var bytes = File.ReadAllBytes(ctx.assetPath);
            var meta = Peek(bytes);
            var compression = NeziaAudioImportSettings.Resolve(ctx);
            // 9 チャンネル以上は圧縮できないので、元のファイルのまま持つ。
            if (compression != NeziaAudioCompression.None && meta.channels is > 0 and <= 8)
            {
                var encoded = Encode(bytes, compression, out var result);
                if (encoded != null)
                {
                    bytes = encoded;
                    meta = Peek(bytes);
                }
                else
                {
                    ctx.LogImportWarning($"[Nezia] 圧縮できなかったので、元のファイルのまま import した ({result}): {ctx.assetPath}");
                }
            }

            // クリップだけが使う付属データなので、Project ウィンドウには出さない。
            var data = new TextAsset(new System.ReadOnlySpan<byte>(bytes))
            {
                name = Path.GetFileNameWithoutExtension(ctx.assetPath) + " (encoded)",
                hideFlags = HideFlags.HideInHierarchy,
            };
            var clip = ScriptableObject.CreateInstance<NeziaAudioClip>();
            // int に収まらない長さは現実的に無いがクランプしておく。
            var totalSamples = (int)System.Math.Min(meta.total_frames, int.MaxValue);
            NeziaAudioClipImportAccess.Populate(
                clip, data, (int)meta.sample_rate, meta.channels, totalSamples, logicalName);
            foreach (var (asset, importer) in SettingFields) asset.SetValue(clip, importer.GetValue(this));

            ctx.AddObjectToAsset("main", clip);
            ctx.AddObjectToAsset("encoded", data);
            ctx.SetMainObject(clip);
        }

        /// <summary>メタデータを読む。読めなければすべて 0。</summary>
        private static unsafe NeziaAudioMetadata Peek(byte[] bytes)
        {
            var meta = default(NeziaAudioMetadata);
            if (bytes.Length == 0) return meta;
            fixed (byte* p = bytes)
                return LibNezia.nezia_audio_peek_metadata(p, (nuint)bytes.Length, &meta) == NeziaResult.Ok
                    ? meta
                    : default;
        }

        /// <summary>圧縮する。できなければ <c>null</c>。</summary>
        private static unsafe byte[] Encode(byte[] bytes, NeziaAudioCompression compression, out NeziaResult result)
        {
            var layer = compression switch
            {
                NeziaAudioCompression.Low => 0u,
                NeziaAudioCompression.Medium => 1u,
                _ => 2u,
            };
            var encoded = default(NeziaBytes);
            fixed (byte* p = bytes)
                result = LibNezia.nezia_audio_encode_adpcm(p, (nuint)bytes.Length, layer, &encoded);
            if (result != NeziaResult.Ok) return null;
            try { return new System.ReadOnlySpan<byte>(encoded.ptr, checked((int)encoded.len)).ToArray(); }
            finally { LibNezia.nezia_bytes_free(encoded); }
        }
    }
}
