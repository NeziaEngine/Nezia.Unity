using System.Globalization;
using System.Text;
using Nezia.Unity;

namespace Nezia.Unity.Editor.Preview
{
    /// <summary>
    /// IP-6: アセットを nezia-cli の protojson 入力 (MixerDef / ClipParams) へ変換する。
    ///
    /// JSON スキーマは nezia-core proto/nezia/v1/daemon.proto の定義そのもの
    /// (cli は protojson でそのままパースする)。フィールド名は lowerCamelCase。
    /// </summary>
    internal static class NeziaPreviewJson
    {
        // ─── MixerDef ─────────────────────────────────────────────

        /// <summary><see cref="NeziaMixerAsset"/> を MixerDef JSON へ変換する。</summary>
        internal static string BuildMixerJson(NeziaMixerAsset mixer)
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"buses\":[");
            for (var i = 0; i < mixer.Buses.Count; i++)
            {
                var bus = mixer.Buses[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"name\":").Append(Quote(bus.name));
                if (!string.IsNullOrEmpty(bus.parent))
                {
                    sb.Append(",\"parent\":").Append(Quote(bus.parent));
                }
                sb.Append(",\"gain\":").Append(F(bus.gain));
                if (bus.muted) sb.Append(",\"muted\":true");
                NeziaPreviewParameters.AppendBusLinks(sb, bus);
                if (bus.effects != null && bus.effects.Count > 0)
                {
                    sb.Append(",\"effects\":[");
                    for (var e = 0; e < bus.effects.Count; e++)
                    {
                        if (e > 0) sb.Append(',');
                        AppendBusEffect(sb, bus.effects[e]);
                    }
                    sb.Append(']');
                }
                sb.Append('}');
            }
            sb.Append(']');

            if (mixer.Sends != null && mixer.Sends.Count > 0)
            {
                sb.Append(",\"sends\":[");
                for (var i = 0; i < mixer.Sends.Count; i++)
                {
                    var send = mixer.Sends[i];
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"sourceBus\":").Append(Quote(send.source));
                    if (send.target == NeziaMixerAsset.SendTargetKind.CompressorSidechain)
                    {
                        sb.Append(",\"compressor\":{\"bus\":").Append(Quote(send.targetBus))
                            .Append(",\"effectIndex\":").Append(send.targetEffectIndex).Append('}');
                    }
                    else
                    {
                        sb.Append(",\"targetBus\":").Append(Quote(send.targetBus));
                    }
                    sb.Append(",\"position\":").Append(ChainPosition(send.position == NeziaSendPosition.Pre));
                    sb.Append(",\"gain\":").Append(F(send.gain)).Append('}');
                }
                sb.Append(']');
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendBusEffect(StringBuilder sb, NeziaMixerAsset.BusEffect effect)
        {
            sb.Append("{\"position\":")
                .Append(ChainPosition(effect.position == NeziaEffectPosition.Pre))
                .Append(",\"enabled\":").Append(effect.enabled ? "true" : "false");
            switch (effect)
            {
                case NeziaMixerAsset.LowPass lp:
                    sb.Append(",\"lowPass\":{\"cutoff\":").Append(F(lp.cutoff))
                        .Append(",\"q\":").Append(F(lp.q)).Append('}');
                    break;
                case NeziaMixerAsset.HighPass hp:
                    sb.Append(",\"highPass\":{\"cutoff\":").Append(F(hp.cutoff))
                        .Append(",\"q\":").Append(F(hp.q)).Append('}');
                    break;
                case NeziaMixerAsset.Reverb rv:
                    sb.Append(",\"reverb\":{\"roomSize\":").Append(F(rv.roomSize))
                        .Append(",\"damping\":").Append(F(rv.damping))
                        .Append(",\"wet\":").Append(F(rv.wet))
                        .Append(",\"dry\":").Append(F(rv.dry))
                        .Append(",\"width\":").Append(F(rv.width)).Append('}');
                    break;
                case NeziaMixerAsset.Compressor cp:
                    sb.Append(",\"compressor\":{\"thresholdDb\":").Append(F(cp.thresholdDb))
                        .Append(",\"ratio\":").Append(F(cp.ratio))
                        .Append(",\"attackMs\":").Append(F(cp.attackMs))
                        .Append(",\"releaseMs\":").Append(F(cp.releaseMs))
                        .Append(",\"kneeDb\":").Append(F(cp.kneeDb))
                        .Append(",\"makeupDb\":").Append(F(cp.makeupDb)).Append('}');
                    break;
            }
            NeziaPreviewParameters.AppendEffectLinks(sb, effect);
            sb.Append('}');
        }

        // ─── ClipParams ───────────────────────────────────────────

        /// <summary>
        /// <see cref="NeziaSoundAsset"/> の音響デフォルトを ClipParams JSON へ変換する。
        /// 適用対象: priority / spatial (SpatialBlend &gt; 0 のとき) / effects / sends /
        /// ゲームパラメータ。
        /// AttenuationCurve 設定時は ATTENUATION_MODEL_CUSTOM + curve_points を出力する
        /// (daemon 側 Nezia#62 対応。実機の「curve 優先」規則と同じ)。
        ///
        /// <para>
        /// effects の注意: Source 直挿しの Reverb / Compressor は core のサウンド
        /// スレッドが silently drop するため音に影響しない (実機 FFI 経路も同挙動)。
        /// preview では送らずスキップし、警告ログで Aux Bus + Send への誘導を出す。
        /// sends は宛先が Bus のもののみ対応 (Compressor sidechain は daemon proto
        /// 未対応)。宛先 mixer が OutputMixerAsset と異なる send もロード外なのでスキップ。
        /// </para>
        /// </summary>
        internal static string BuildClipJson(NeziaSoundAsset asset)
        {
            var sb = new StringBuilder(128);
            sb.Append('{');
            // proto 側の規約: priority 0 は「デフォルト 128」なので、最高優先度 0 は 1 に丸める。
            var priority = asset.Priority <= 0 ? 1 : asset.Priority;
            sb.Append("\"priority\":").Append(priority);

            if (asset.SpatialBlend > 0f)
            {
                // 実機と同じ優先順: AttenuationCurve 設定時は RolloffMode より curve が勝つ。
                var curve = asset.AttenuationCurve;
                var model = curve != null
                    ? "ATTENUATION_MODEL_CUSTOM"
                    : asset.RolloffMode switch
                    {
                        NeziaRolloffMode.None => "ATTENUATION_MODEL_NONE",
                        NeziaRolloffMode.Linear => "ATTENUATION_MODEL_LINEAR",
                        NeziaRolloffMode.Exponential => "ATTENUATION_MODEL_EXPONENTIAL",
                        _ => "ATTENUATION_MODEL_INVERSE_DISTANCE",
                    };
                sb.Append(",\"spatial\":{\"model\":\"").Append(model).Append('"')
                    .Append(",\"minDistance\":").Append(F(asset.MinDistance))
                    .Append(",\"maxDistance\":").Append(F(asset.MaxDistance))
                    .Append(",\"rolloff\":1.0")
                    .Append(",\"dopplerLevel\":")
                    .Append(F(UnityEngine.Mathf.Clamp01(asset.DopplerLevel)));
                if (curve != null)
                {
                    // 正規化距離 0..1 等間隔の gain 制御点。daemon → core が
                    // 64 サンプル LUT へ再サンプリングする。
                    sb.Append(",\"curvePoints\":[");
                    var pts = curve.SamplePoints();
                    for (var i = 0; i < pts.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(F(pts[i]));
                    }
                    sb.Append(']');
                }
                sb.Append('}');
            }

            AppendClipEffects(sb, asset);
            AppendClipSends(sb, asset);
            NeziaPreviewParameters.AppendSoundLinks(sb, asset);

            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>Clip 起点の effect chain を ClipParams.effects へ出力する。</summary>
        private static void AppendClipEffects(StringBuilder sb, NeziaSoundAsset asset)
        {
            var effects = asset.Effects;
            if (effects == null || effects.Count == 0)
            {
                return;
            }

            var first = true;
            foreach (var effect in effects)
            {
                if (effect == null)
                {
                    continue;
                }
                // Source 直の Reverb / Compressor は core が silently drop するため
                // 送っても無意味 (実機でも鳴らない)。スロットを浪費しないよう送らない。
                if (effect is NeziaSoundAsset.Reverb or NeziaSoundAsset.Compressor)
                {
                    UnityEngine.Debug.LogWarning(
                        $"[Nezia] preview: {asset.name} の Source 直挿し {effect.Kind} は " +
                        "core が Bus 専用のため適用されません (実機でも同様)。" +
                        "Aux Bus + Send 経由を使ってください。");
                    continue;
                }
                // Source 対象の Post-Spatial chain も core 未実装で silently drop される
                // (audio_thread/effect.rs、Phase 2-3 の残課題)。SourceEffect の既定
                // position が Post なので既定のままだと実機でも無音適用になる。
                if (effect.position == NeziaEffectPosition.Post)
                {
                    UnityEngine.Debug.LogWarning(
                        $"[Nezia] preview: {asset.name} の {effect.Kind} は position=Post のため " +
                        "適用されません (Source の Post-Spatial は core 未実装、実機でも同様)。" +
                        "Pre に変更してください。");
                    continue;
                }

                sb.Append(first ? ",\"effects\":[" : ",");
                first = false;
                sb.Append("{\"position\":")
                    .Append(ChainPosition(effect.position == NeziaEffectPosition.Pre))
                    .Append(",\"enabled\":").Append(effect.enabled ? "true" : "false");
                switch (effect)
                {
                    case NeziaSoundAsset.LowPass lp:
                        sb.Append(",\"lowPass\":{\"cutoff\":").Append(F(lp.cutoff))
                            .Append(",\"q\":").Append(F(lp.q)).Append('}');
                        break;
                    case NeziaSoundAsset.HighPass hp:
                        sb.Append(",\"highPass\":{\"cutoff\":").Append(F(hp.cutoff))
                            .Append(",\"q\":").Append(F(hp.q)).Append('}');
                        break;
                }
                sb.Append('}');
            }
            if (!first)
            {
                sb.Append(']');
            }
        }

        /// <summary>Clip 起点の Aux Send を ClipParams.sends へ出力する。</summary>
        private static void AppendClipSends(StringBuilder sb, NeziaSoundAsset asset)
        {
            var sends = asset.Sends;
            if (sends == null || sends.Count == 0)
            {
                return;
            }

            var first = true;
            foreach (var send in sends)
            {
                if (send == null || string.IsNullOrEmpty(send.targetBus))
                {
                    continue;
                }
                if (send.target == NeziaMixerAsset.SendTargetKind.CompressorSidechain)
                {
                    UnityEngine.Debug.LogWarning(
                        $"[Nezia] preview: {asset.name} の Compressor sidechain send は " +
                        "preview 未対応のためスキップします (実機では有効)。");
                    continue;
                }
                // preview daemon にロードされるのは OutputMixerAsset のみ。
                // 別 mixer 宛の send はバス名解決できないのでスキップ。
                var sendMixer = send.mixerAsset != null ? send.mixerAsset : asset.OutputMixerAsset;
                if (sendMixer != asset.OutputMixerAsset || sendMixer == null)
                {
                    UnityEngine.Debug.LogWarning(
                        $"[Nezia] preview: {asset.name} の send ({send.targetBus}) は " +
                        "OutputMixerAsset と別の mixer 宛のため preview ではスキップします。");
                    continue;
                }

                sb.Append(first ? ",\"sends\":[" : ",");
                first = false;
                sb.Append("{\"targetBus\":").Append(Quote(send.targetBus))
                    .Append(",\"position\":")
                    .Append(ChainPosition(send.position == NeziaSendPosition.Pre))
                    .Append(",\"gain\":").Append(F(send.gain))
                    .Append('}');
            }
            if (!first)
            {
                sb.Append(']');
            }
        }

        // ─── ヘルパ ───────────────────────────────────────────────

        private static string ChainPosition(bool pre) =>
            pre ? "\"CHAIN_POSITION_PRE\"" : "\"CHAIN_POSITION_POST\"";

        /// <summary>float を JSON 数値として安定表記する (カルチャ非依存)。</summary>
        private static string F(float value) =>
            value.ToString("0.0###", CultureInfo.InvariantCulture);

        /// <summary>JSON 文字列リテラルへの最小エスケープ。</summary>
        internal static string Quote(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "\"\"";
            }
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
