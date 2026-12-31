using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nezia.Unity.Editor.Preview
{
    /// <summary>
    /// 試聴でのゲームパラメータ: cli に渡す JSON・引数と、スライダーで試す値。
    ///
    /// <para>
    /// 実機では距離と向きをエンジンが求めるが、試聴ではどれもスライダーの値で動かす。試聴の音には
    /// 位置が無く、離れたときや後ろを向いたときの鳴り方を確かめられないため。
    /// 実機で動かないつなぎ (2D の音やバスでの距離・向き) は、実機と同じく既定値のままにする。
    /// </para>
    /// </summary>
    internal static class NeziaPreviewParameters
    {
        // ネイティブの上限 (Clip 1 つのつなぎ)。
        private const int MaxClipLinks = 4;

        // ─── JSON (GameParamLink / EffectParamLink) ───────────────

        /// <summary>サウンドのつなぎを <c>,"params":[...]</c> として書く。無ければ何も書かない。</summary>
        internal static void AppendSoundLinks(StringBuilder sb, NeziaSoundAsset asset)
        {
            if (asset.Parameters == null) return;
            int n = 0;
            foreach (var p in asset.Parameters)
            {
                if (p == null || !IsUsable(p.parameter, p.curve)) continue;
                if (n == MaxClipLinks) break;
                sb.Append(n++ == 0 ? ",\"params\":[{" : ",{").Append("\"target\":").Append(p.target switch
                {
                    NeziaParameterTarget.Pitch => "\"GAME_PARAM_TARGET_PITCH\"",
                    NeziaParameterTarget.LowPass => "\"GAME_PARAM_TARGET_LOW_PASS\"",
                    _ => "\"GAME_PARAM_TARGET_VOLUME\"",
                });
                AppendParamAndCurve(sb, p.parameter, p.curve, Moves(p.parameter, asset.SpatialBlend > 0f));
            }
            if (n > 0) sb.Append(']');
        }

        /// <summary>バスの音量のつなぎを <c>,"params":[...]</c> として書く。</summary>
        internal static void AppendBusLinks(StringBuilder sb, NeziaMixerAsset.BusNode bus)
        {
            if (bus.parameters == null) return;
            bool any = false;
            foreach (var p in bus.parameters)
            {
                if (p == null || !IsUsable(p.parameter, p.curve)) continue;
                sb.Append(any ? ",{" : ",\"params\":[{").Append("\"target\":\"GAME_PARAM_TARGET_VOLUME\"");
                any = true;
                AppendParamAndCurve(sb, p.parameter, p.curve, Moves(p.parameter, false));
            }
            if (any) sb.Append(']');
        }

        /// <summary>バスのエフェクトのつなぎを <c>,"links":[...]</c> として書く。</summary>
        internal static void AppendEffectLinks(StringBuilder sb, NeziaMixerAsset.BusEffect effect)
        {
            if (effect?.parameters == null) return;
            // 同じ項目に 2 つはつなげない。実機と同じく先のものを使う。
            var used = new HashSet<byte>();
            foreach (var p in effect.parameters)
            {
                if (p == null || !IsUsable(p.parameter, p.curve)
                    || p.effectParameter >= NeziaEffectParameterInfo.For(effect.Kind).Length
                    || !used.Add(p.effectParameter)) continue;
                sb.Append(used.Count == 1 ? ",\"links\":[{" : ",{")
                    .Append("\"effectParam\":").Append(p.effectParameter);
                AppendParamAndCurve(sb, p.parameter, p.curve, Moves(p.parameter, false));
            }
            if (used.Count > 0) sb.Append(']');
        }

        private static void AppendParamAndCurve(
            StringBuilder sb, NeziaGameParameter p, AnimationCurve curve, bool moves)
        {
            bool game = p.Source == NeziaGameParameterSource.Game;
            sb.Append(",\"param\":{\"name\":").Append(NeziaPreviewJson.Quote(p.LogicalName))
                .Append(",\"min\":").Append(F(p.MinValue))
                .Append(",\"max\":").Append(F(p.MaxValue))
                .Append(",\"defaultValue\":").Append(F(p.DefaultValue))
                .Append(",\"riseSeconds\":").Append(F(game ? p.RiseSeconds : 0f))
                .Append(",\"fallSeconds\":").Append(F(game ? p.FallSeconds : 0f))
                .Append("},\"curve\":[");
            if (moves)
            {
                var points = new float[NeziaParameterCurves.Samples];
                NeziaParameterCurves.Sample(p, curve, points);
                for (int i = 0; i < points.Length; i++)
                    sb.Append(i > 0 ? "," : "").Append(F(points[i]));
            }
            else sb.Append(F(curve.Evaluate(Mathf.Clamp(p.DefaultValue, p.MinValue, p.MaxValue))));
            sb.Append("]}");
        }

        /// <summary>実機で登録できるつなぎか。</summary>
        private static bool IsUsable(NeziaGameParameter p, AnimationCurve curve)
            => p != null && p.MinValue < p.MaxValue && curve != null && curve.length > 0;

        /// <summary>実機で値が動くか。距離と向きは 3D の音だけで動く。</summary>
        private static bool Moves(NeziaGameParameter p, bool is3D)
            => p.Source == NeziaGameParameterSource.Game || is3D;

        // ─── スライダーで試す値 ───────────────────────────────────

        /// <summary>試聴する音と、その出力先の Mixer で動くパラメータ (重複なし、音のものが先)。</summary>
        internal static List<NeziaGameParameter> Collect(NeziaSoundAsset asset)
        {
            var found = new List<NeziaGameParameter>();
            var names = new HashSet<uint>();
            void Add(NeziaGameParameter p, AnimationCurve curve, bool is3D)
            {
                if (IsUsable(p, curve) && Moves(p, is3D) && names.Add(NeziaLogicalId.FromName(p.LogicalName).Value))
                    found.Add(p);
            }
            if (asset.Parameters != null)
                foreach (var p in asset.Parameters)
                    if (p != null) Add(p.parameter, p.curve, asset.SpatialBlend > 0f);
            if (asset.OutputMixerAsset == null) return found;
            foreach (var bus in asset.OutputMixerAsset.Buses)
            {
                if (bus.parameters != null)
                    foreach (var p in bus.parameters)
                        if (p != null) Add(p.parameter, p.curve, false);
                if (bus.effects == null) continue;
                foreach (var e in bus.effects)
                    if (e?.parameters != null)
                        foreach (var p in e.parameters)
                            if (p != null) Add(p.parameter, p.curve, false);
            }
            return found;
        }

        private static string Key(NeziaGameParameter p)
            => "Nezia.Preview.Parameter." + NeziaLogicalId.FromName(p.LogicalName).Value;

        /// <summary>試している値。エディタを閉じるまで、アセットをまたいで残る。</summary>
        internal static float GetValue(NeziaGameParameter p)
            => Mathf.Clamp(SessionState.GetFloat(Key(p), p.DefaultValue), p.MinValue, p.MaxValue);

        internal static void SetValue(NeziaGameParameter p, float value) => SessionState.SetFloat(Key(p), value);

        /// <summary>引数に書けない名前か (理由は <c>BuildPlan</c> のバス名と同じ)。</summary>
        internal static bool HasBadName(NeziaGameParameter p) => p.LogicalName.IndexOfAny(new[] { '"', '\\' }) >= 0;

        /// <summary>cli の <c>param set</c> の引数。</summary>
        internal static string SetArguments(IEnumerable<KeyValuePair<string, float>> values)
        {
            var sb = new StringBuilder("param set");
            foreach (var (name, value) in values)
                sb.Append(" \"").Append(name).Append("\" ").Append(F(value));
            return sb.ToString();
        }

        private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}
