using System;
using System.Collections.Generic;
using System.Linq;
using Nezia.Unity.Editor.Preview;
using UnityEngine;

namespace Nezia.Unity.Editor.Macros
{
    /// <summary>
    /// 意図マクロ 1 種類。強さ 0〜1 の値を <see cref="Points"/> 点の表で持ち、つまみを動かす間は
    /// nezia-cli を呼ばずに表から読む。
    /// </summary>
    internal sealed class NeziaMacro
    {
        /// <summary>表の点数。0.01 刻みの強さは、nezia-cli の計算と同じ値になる。</summary>
        internal const int Points = 101;

        internal sealed class Effect
        {
            internal NeziaEffectKind Kind;
            internal NeziaEffectPosition Position;
            /// <summary>項目ごとの表。強さで動かない項目は 1 点だけ。並びは <see cref="FieldNames"/>。</summary>
            internal float[][] Tables;

            internal bool Moves(int item) => Tables[item].Length > 1;

            internal float Value(int item, float amount)
            {
                var table = Tables[item];
                float at = Mathf.Clamp01(amount) * (table.Length - 1);
                // 0.29f × 100 = 28.999998 のような誤差で、隣の点と混ぜない。
                int nearest = Mathf.RoundToInt(at);
                if (Mathf.Abs(at - nearest) < 1e-4f) return table[nearest];
                int i = (int)at;
                return Mathf.Lerp(table[i], table[i + 1], at - i);
            }
        }

        internal string Name, Label, Description;
        /// <summary>サウンドにも付けられるか。false ならバスだけ。</summary>
        internal bool OnSound;
        internal Effect[] Effects;

        /// <summary>
        /// エフェクトの項目のフィールド名。アセットと nezia-cli の JSON で共通。
        /// 並びはネイティブのパラメータの番号 (<see cref="NeziaEffectParameterInfo"/> と同じ)。
        /// </summary>
        internal static string[] FieldNames(NeziaEffectKind kind) => kind switch
        {
            NeziaEffectKind.LowPass or NeziaEffectKind.HighPass => new[] { "cutoff", "q" },
            NeziaEffectKind.Reverb => new[] { "roomSize", "damping", "wet", "dry", "width" },
            NeziaEffectKind.Compressor =>
                new[] { "thresholdDb", "ratio", "attackMs", "releaseMs", "kneeDb", "makeupDb" },
            _ => Array.Empty<string>(),
        };

        /// <summary><c>macro list</c> の 1 件と、<c>macro resolve --points</c> の応答から作る。</summary>
        internal static NeziaMacro From(NeziaCliClient.Response.Macro info, NeziaCliClient.Response resolved)
        {
            var effects = resolved.effects.Select(e =>
            {
                var (kind, values) = e.Read();
                return new Effect
                {
                    Kind = kind,
                    Position = e.position == "CHAIN_POSITION_POST" ? NeziaEffectPosition.Post : NeziaEffectPosition.Pre,
                    Tables = FieldNames(kind)
                        .Select(f => new[] { (float)typeof(NeziaCliClient.Response.EffectValues).GetField(f).GetValue(values) })
                        .ToArray(),
                };
            }).ToArray();
            foreach (var c in resolved.curves) effects[c.effect].Tables[c.effectParam] = c.curve;
            return new NeziaMacro
            {
                Name = info.name, Label = info.label, Description = info.description, OnSound = info.sound,
                Effects = effects,
            };
        }
    }

    /// <summary>
    /// 意図マクロの一覧。レシピは nezia-core の authoring-core にあり、nezia-cli から 1 回だけ取る
    /// (スクリプトの再読み込みまで残る)。
    /// </summary>
    internal static class NeziaMacroLibrary
    {
        /// <summary>取れていなければ null。</summary>
        internal static IReadOnlyList<NeziaMacro> All { get; private set; }

        /// <summary>取れなかった理由。</summary>
        internal static string Error { get; private set; }

        private static Action _waiting;

        internal static NeziaMacro Find(string name) => All?.FirstOrDefault(m => m.Name == name);

        /// <summary>
        /// 一覧を取り、終わったら (失敗しても) メインスレッドで <paramref name="done"/> を呼ぶ。
        /// 取れているか、前回失敗していて <paramref name="retry"/> でなければ何もしない。
        /// </summary>
        internal static void Load(Action done, bool retry = false)
        {
            if (All != null || (Error != null && !retry)) return;
            bool loading = _waiting != null;
            _waiting += done;
            if (loading) return;
            Error = null;
            NeziaPreviewSession.QueryAsync(Fetch, result =>
            {
                (All, Error) = result;
                var waiting = _waiting;
                _waiting = null;
                waiting?.Invoke();
            });
        }

        /// <summary>バックグラウンドで動く。<paramref name="notReady"/> は daemon を起動できなかった理由。</summary>
        internal static (IReadOnlyList<NeziaMacro>, string) Fetch(string notReady)
        {
            if (notReady != null) return (null, notReady);
            var list = NeziaCliClient.Run("macro list");
            if (!list.ok) return (null, list.ErrorText);
            var macros = new List<NeziaMacro>();
            foreach (var info in list.macros)
            {
                var resolved = NeziaCliClient.Run($"macro resolve {info.name} 0 --points {NeziaMacro.Points}");
                if (!resolved.ok) return (null, resolved.ErrorText);
                macros.Add(NeziaMacro.From(info, resolved));
            }
            return (macros, null);
        }

        /// <summary>(テスト用)</summary>
        internal static void Set(IReadOnlyList<NeziaMacro> macros) => (All, Error) = (macros, null);
    }
}
