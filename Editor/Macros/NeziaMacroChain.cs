using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Nezia.Unity.Editor.Macros
{
    /// <summary>
    /// エフェクトの並びに、意図マクロの結果を書き込む。<typeparamref name="T"/> は
    /// <see cref="NeziaMixerAsset.BusEffect"/> か <see cref="NeziaSoundAsset.SourceEffect"/>。
    /// </summary>
    internal static class NeziaMacroChain<T> where T : class
    {
        private static readonly bool s_bus = typeof(T) == typeof(NeziaMixerAsset.BusEffect);

        internal static NeziaMacroMemo MemoOf(T effect) => effect switch
        {
            NeziaMixerAsset.BusEffect b => b.macro,
            NeziaSoundAsset.SourceEffect s => s.macro,
            _ => null,
        };

        /// <summary>並びに入っているマクロ (最初のエフェクトの順)。</summary>
        internal static List<NeziaMacroMemo> Memos(IEnumerable<T> effects)
            => effects.Select(MemoOf).Where(m => m != null).Distinct().ToList();

        internal static NeziaMacroMemo Add(List<T> effects, NeziaMacro macro)
        {
            var memo = new NeziaMacroMemo { name = macro.Name };
            Write(effects, memo, macro);
            return memo;
        }

        internal static void Remove(List<T> effects, NeziaMacroMemo memo)
            => effects.RemoveAll(e => MemoOf(e) == memo);

        /// <summary>控えを消し、普通のエフェクトにする。値は変わらない。</summary>
        internal static void Expand(List<T> effects, NeziaMacroMemo memo)
        {
            foreach (var e in effects)
                if (MemoOf(e) == memo) SetMemo(e, null);
        }

        /// <summary>
        /// 控えのとおりに計算し、エフェクトへ書く。種類が変わって並びが合わなければ、同じ場所に作り直す。
        /// </summary>
        internal static void Write(List<T> effects, NeziaMacroMemo memo, NeziaMacro macro)
        {
            memo.name = macro.Name;
            var own = effects.Where(e => MemoOf(e) == memo).ToList();
            if (!own.Select(KindOf).SequenceEqual(macro.Effects.Select(e => e.Kind)))
            {
                int at = own.Count > 0 ? effects.IndexOf(own[0]) : effects.Count;
                Remove(effects, memo);
                own = macro.Effects.Select(e => Create(e.Kind)).ToList();
                effects.InsertRange(at, own);
            }
            bool linked = s_bus && memo.linked && IsUsable(memo.parameter, memo.curve);
            float amount = linked
                ? memo.curve.Evaluate(Mathf.Clamp(
                    memo.parameter.DefaultValue, memo.parameter.MinValue, memo.parameter.MaxValue))
                : memo.amount;
            for (int i = 0; i < own.Count; i++)
            {
                var recipe = macro.Effects[i];
                SetMemo(own[i], memo);
                var fields = NeziaMacro.FieldNames(recipe.Kind);
                for (int k = 0; k < fields.Length; k++)
                    own[i].GetType().GetField(fields[k]).SetValue(own[i], recipe.Value(k, amount));
                // ボイスのエフェクトは、どちらを指定しても同じ位置に入る。
                if (own[i] is NeziaSoundAsset.SourceEffect s) s.position = recipe.Position;
                if (own[i] is not NeziaMixerAsset.BusEffect b) continue;
                b.position = recipe.Position;
                b.parameters.Clear();
                if (!linked) continue;
                for (int k = 0; k < fields.Length; k++)
                    if (recipe.Moves(k))
                        b.parameters.Add(new NeziaEffectParameter
                        {
                            effectParameter = (byte)k,
                            parameter = memo.parameter,
                            curve = Bake(memo.parameter, memo.curve, recipe, k),
                        });
            }
        }

        private static bool IsUsable(NeziaGameParameter p, AnimationCurve curve)
            => p != null && p.MinValue < p.MaxValue && curve != null && curve.length > 0;

        /// <summary>
        /// 「パラメータの値 → 強さ」を「パラメータの値 → 項目の値」に変える。
        /// 点はエンジンが読む位置に置き、前後の点を結ぶ線で足りる点は省く (ずれは 0.5% まで)。
        /// </summary>
        private static AnimationCurve Bake(
            NeziaGameParameter p, AnimationCurve amount, NeziaMacro.Effect recipe, int item)
        {
            const int n = NeziaParameterCurves.Samples;
            var y = new float[n];
            NeziaParameterCurves.Sample(p, amount, y);
            for (int i = 0; i < n; i++) y[i] = recipe.Value(item, y[i]);

            var kept = new List<int> { 0 };
            while (kept[^1] < n - 1)
            {
                int from = kept[^1], to = from + 1;
                while (to + 1 < n && FitsLine(y, from, to + 1)) to++;
                kept.Add(to);
            }

            var keys = kept.Select(i => new Keyframe(Mathf.Lerp(p.MinValue, p.MaxValue, i / (n - 1f)), y[i])).ToArray();
            for (int i = 1; i < keys.Length; i++)
            {
                float slope = (keys[i].value - keys[i - 1].value) / (keys[i].time - keys[i - 1].time);
                keys[i - 1].outTangent = keys[i].inTangent = slope;
            }
            keys[0].inTangent = keys[0].outTangent;
            keys[^1].outTangent = keys[^1].inTangent;
            return new AnimationCurve(keys);
        }

        private static bool FitsLine(float[] y, int from, int to)
        {
            for (int i = from + 1; i < to; i++)
            {
                float line = Mathf.Lerp(y[from], y[to], (i - from) / (float)(to - from));
                if (Mathf.Abs(line - y[i]) > 0.005f * Mathf.Abs(y[i]) + 1e-5f) return false;
            }
            return true;
        }

        private static NeziaEffectKind KindOf(T effect) => effect switch
        {
            NeziaMixerAsset.BusEffect b => b.Kind,
            NeziaSoundAsset.SourceEffect s => s.Kind,
            _ => throw new ArgumentException(nameof(effect)),
        };

        private static void SetMemo(T effect, NeziaMacroMemo memo)
        {
            if (effect is NeziaMixerAsset.BusEffect b) b.macro = memo;
            else if (effect is NeziaSoundAsset.SourceEffect s) s.macro = memo;
        }

        private static T Create(NeziaEffectKind kind) => (T)(s_bus
            ? kind switch
            {
                NeziaEffectKind.LowPass => new NeziaMixerAsset.LowPass(),
                NeziaEffectKind.HighPass => new NeziaMixerAsset.HighPass(),
                NeziaEffectKind.Reverb => new NeziaMixerAsset.Reverb(),
                NeziaEffectKind.Compressor => new NeziaMixerAsset.Compressor(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            }
            : (object)(kind switch
            {
                NeziaEffectKind.LowPass => new NeziaSoundAsset.LowPass(),
                NeziaEffectKind.HighPass => (NeziaSoundAsset.SourceEffect)new NeziaSoundAsset.HighPass(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            }));
    }
}
