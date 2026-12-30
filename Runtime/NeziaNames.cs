using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nezia.Unity
{
    /// <summary>名前 (論理 ID) で呼べるアセット。</summary>
    internal interface INeziaNamedAsset
    {
        /// <summary>論理名。未設定ならアセット名。</summary>
        string LogicalName { get; }

        /// <summary>論理名が明示的に設定されているか (false = アセット名を使っている)。</summary>
        bool HasExplicitLogicalName { get; }

        /// <summary>ネイティブに登録する。成功すると名前も登録される。</summary>
        void RegisterNative();

        /// <summary><see cref="NeziaNames"/> 用: 未登録の表に入っているときのキー。</summary>
        uint? PendingNameKey { get; set; }
    }

    /// <summary>
    /// 読み込み済みだが、まだネイティブに登録していないアセットの名前の表。
    ///
    /// <para>
    /// 名前の検索は core の Sound Dictionary が行う。ただし、サウンドの登録には PCM のデコードが
    /// 要るので、アセットを読み込んだだけでは登録しない。この表に載せておき、名前で呼ばれたとき
    /// (または参照で再生されたとき) に登録して core に渡し、表から外す。
    /// </para>
    ///
    /// <para>
    /// アセットは弱参照で持つ。強く参照すると、使われなくなった音を Unity が外せなくなる。
    /// </para>
    /// </summary>
    internal static class NeziaNames
    {
        // FFI の NEZIA_NAMED_* (csbindgen は定数を出力しない)。
        internal const uint KindEvent = 0;
        internal const uint KindSound = 1;

        private static readonly Dictionary<uint, WeakReference<INeziaNamedAsset>> s_pending = new();
        // 複数のアセットが名乗っている名前。その名前で呼ばれたときに警告する。
        private static readonly HashSet<uint> s_conflicts = new();

        /// <summary>表に載せる (載っていれば、今の名前で載せ直す)。</summary>
        internal static void Add(INeziaNamedAsset asset)
        {
            Remove(asset);
            var name = asset.LogicalName;
            if (string.IsNullOrEmpty(name)) return;
            uint key = NeziaLogicalId.FromName(name).Value;
            if (TryGetPending(key, out var other))
            {
                // 明示した名前をアセット名より優先する。どちらも同じなら先に読み込んだ方。
                if (asset.HasExplicitLogicalName == other.HasExplicitLogicalName) s_conflicts.Add(key);
                if (!asset.HasExplicitLogicalName || other.HasExplicitLogicalName) return;
                other.PendingNameKey = null;
            }
            s_pending[key] = new WeakReference<INeziaNamedAsset>(asset);
            asset.PendingNameKey = key;
        }

        // 破棄済みのアセットが残っていれば無視する (OnDisable が呼ばれずに消える場合がある)。
        private static bool TryGetPending(uint key, out INeziaNamedAsset asset)
        {
            asset = null;
            return s_pending.TryGetValue(key, out var weak) && weak.TryGetTarget(out asset)
                && asset is Object o && o != null;
        }

        internal static void Remove(INeziaNamedAsset asset)
        {
            if (asset.PendingNameKey is not { } key) return;
            asset.PendingNameKey = null;
            if (s_pending.TryGetValue(key, out var weak)
                && (!weak.TryGetTarget(out var current) || ReferenceEquals(current, asset))) s_pending.Remove(key);
        }

        /// <summary>
        /// エンジンの初期化時に、読み込み済みの全アセットを載せ直す。Enter Play Mode で
        /// Domain Reload がオフだと OnEnable が呼ばれないため、ここで作り直す。
        /// </summary>
        internal static void Rebuild()
        {
            s_pending.Clear();
            s_conflicts.Clear();
            foreach (var a in Resources.FindObjectsOfTypeAll<NeziaSoundAsset>()) Add(a);
            foreach (var a in Resources.FindObjectsOfTypeAll<NeziaEventAsset>()) Add(a);
        }

        /// <summary>ネイティブに登録したアセットの名前を core に渡す。登録を解除すると core が名前も消す。</summary>
        internal static unsafe void OnRegistered(
            Nezia.Native.NeziaEngine* engine, INeziaNamedAsset asset, uint kind, uint index, uint generation)
        {
            Remove(asset);
            var name = asset.LogicalName;
            if (string.IsNullOrEmpty(name)) return;
            var entry = new NeziaNameEntry
            {
                name = NeziaLogicalId.FromName(name).Value,
                kind = kind,
                index = index,
                generation = generation,
            };
            var result = LibNezia.nezia_names_register(engine, &entry, 1, null);
            // 外れたアセットがまだ名乗っているだけなら、片付けて登録し直す。
            if (result != NeziaResult.Ok && NeziaAssetWatch.ReleaseDestroyed())
                result = LibNezia.nezia_names_register(engine, &entry, 1, null);
            if (result != NeziaResult.Ok)
                s_conflicts.Add(entry.name);
        }

        /// <summary>名前で呼ぶ直前に、その名前のアセットが未登録なら登録する。</summary>
        internal static void EnsureRegistered(NeziaLogicalId id, string nameForLog)
        {
            if (TryGetPending(id.Value, out var asset)) asset.RegisterNative();
            if (s_conflicts.Count > 0 && s_conflicts.Remove(id.Value)) // 警告は 1 回だけ
                Debug.LogWarning(
                    $"[Nezia] 名前 '{nameForLog ?? id.ToString()}' を複数のアセットが使っています " +
                    "(名前の重複またはハッシュの衝突)。どれか 1 つだけが鳴ります。logicalName を変えてください。");
        }
    }
}
