using System;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// バス（ミキサーノード）へのハンドル。
    ///
    /// <para>
    /// マスターバス直下、または既存バス配下に <see cref="Create"/> で生成する。
    /// <see cref="Destroy"/> されない限りエンジン終了時まで生存する。
    /// </para>
    /// </summary>
    public readonly struct NeziaBus : IEquatable<NeziaBus>
    {
        internal readonly NeziaEntityId Id;

        internal NeziaBus(NeziaEntityId id) { Id = id; }

        // ネイティブ側の INVALID は `{ index: u32::MAX, generation: 0 }`。
        // (0, 0) は有効な ID（マスターバス・最初に spawn されたエンティティ等）なので、
        // INVALID 判定の根拠に使ってはいけない。
        public bool IsValid => Id.index != uint.MaxValue;
        public static NeziaBus Invalid => new NeziaBus(new NeziaEntityId { index = uint.MaxValue, generation = 0 });

        /// <summary>
        /// マスターバス直下に新しいバスを生成する。上限 (<see cref="NeziaSettings.MaxBuses"/>) に達していると
        /// 警告を出して <see cref="Invalid"/> を返す。
        /// </summary>
        public static unsafe NeziaBus Create(float gain = 1.0f)
        {
            var id = LibNezia.nezia_bus_create(NeziaEngine.RequireHandle(), gain);
            return WarnIfFailed(new NeziaBus(id));
        }

        /// <summary>
        /// 指定した親バス配下に新しいバスを生成する。上限 (<see cref="NeziaSettings.MaxBuses"/>) に達していると
        /// 警告を出して <see cref="Invalid"/> を返す。
        /// </summary>
        public static unsafe NeziaBus CreateRouted(NeziaBus parent, float gain = 1.0f)
        {
            var id = LibNezia.nezia_bus_create_routed(NeziaEngine.RequireHandle(), gain, parent.Id);
            return WarnIfFailed(new NeziaBus(id));
        }

        private static NeziaBus WarnIfFailed(NeziaBus bus)
        {
            if (!bus.IsValid)
                Debug.LogWarning(
                    $"[Nezia] バスを作れませんでした。上限 (マスターを含めて {NeziaEngine.Config.max_buses}) に達したか、" +
                    "親バスが無効です。上限は Project Settings > Nezia の Max Buses で変えられます。");
            return bus;
        }

        /// <summary>このバスのゲインを設定する。</summary>
        public unsafe float Gain
        {
            set
            {
                var r = LibNezia.nezia_bus_set_gain(NeziaEngine.RequireHandle(), Id, value);
                NeziaException.ThrowIfError(r, "bus set gain");
            }
        }

        /// <summary>このバスのミュートを設定する。</summary>
        public unsafe bool Muted
        {
            set
            {
                var r = LibNezia.nezia_bus_set_muted(NeziaEngine.RequireHandle(), Id, value ? (byte)1 : (byte)0);
                NeziaException.ThrowIfError(r, "bus set muted");
            }
        }

        /// <summary>出力先バスを変更する。循環は <see cref="NeziaErrorCode.BusLoopDetected"/> として例外化される。</summary>
        public unsafe void SetOutput(NeziaBus parent)
        {
            var r = LibNezia.nezia_bus_set_output(NeziaEngine.RequireHandle(), Id, parent.Id);
            NeziaException.ThrowIfError(r, "bus set output");
        }

        /// <summary>
        /// このバスのエフェクトチェーン末尾にエフェクトを追加する。上限に達していると
        /// 警告を出して <see cref="NeziaEffect.Invalid"/> を返す。Reverb / Compressor の上限は
        /// <see cref="NeziaSettings.MaxReverbs"/> / <see cref="NeziaSettings.MaxCompressors"/>。
        /// </summary>
        public unsafe NeziaEffect AddEffect(NeziaEffectKind kind, NeziaEffectPosition position = NeziaEffectPosition.Post)
        {
            var id = LibNezia.nezia_effect_add(
                NeziaEngine.RequireHandle(),
                Native.NeziaEffectTargetKind.Bus, Id,
                (Native.NeziaEffectKind)(byte)kind,
                (Native.NeziaEffectPosition)(byte)position);
            var effect = new NeziaEffect(id, kind);
            if (!effect.IsValid)
                Debug.LogWarning($"[Nezia] バスに {kind} を追加できませんでした。{EffectLimitHint(kind)}");
            return effect;
        }

        private static string EffectLimitHint(NeziaEffectKind kind)
        {
            const string other = "1 本のバスに挿せる数を超えたか、バスが無効です。";
            var cfg = NeziaEngine.Config;
            return kind switch
            {
                NeziaEffectKind.Reverb =>
                    $"Reverb の上限 ({cfg.max_reverbs}) に達したか、{other}上限は Project Settings > Nezia の Max Reverbs で変えられます。",
                NeziaEffectKind.Compressor =>
                    $"Compressor の上限 ({cfg.max_compressors}) に達したか、{other}上限は Project Settings > Nezia の Max Compressors で変えられます。",
                _ => $"エフェクトの総数の上限に達したか、{other}",
            };
        }

        /// <summary>
        /// 追加した Compressor の sidechain 駆動を on/off する。
        /// <see cref="NeziaSend.AddBusToCompressor"/> は内部で自動 on にするため、後から off にする際に使う。
        /// </summary>
        public static unsafe void BindCompressorSidechain(NeziaEffect compressor, bool enabled)
        {
            if (compressor.Kind != NeziaEffectKind.Compressor)
                throw new ArgumentException("compressor must be NeziaEffectKind.Compressor", nameof(compressor));
            var r = LibNezia.nezia_compressor_bind_sidechain(
                NeziaEngine.RequireHandle(), compressor.Id, enabled ? (byte)1 : (byte)0);
            NeziaException.ThrowIfError(r, "compressor bind sidechain");
        }

        /// <summary>このバスを削除する。マスターバスは削除できない。</summary>
        public unsafe void Destroy()
        {
            if (!IsValid) return;
            var r = LibNezia.nezia_bus_destroy(NeziaEngine.RequireHandle(), Id);
            NeziaException.ThrowIfError(r, "bus destroy");
        }

        public bool Equals(NeziaBus other) => Id.index == other.Id.index && Id.generation == other.Id.generation;
        public override bool Equals(object obj) => obj is NeziaBus b && Equals(b);
        public override int GetHashCode() => unchecked((int)(Id.index * 397 ^ Id.generation));
        public static bool operator ==(NeziaBus a, NeziaBus b) => a.Equals(b);
        public static bool operator !=(NeziaBus a, NeziaBus b) => !a.Equals(b);
    }
}
