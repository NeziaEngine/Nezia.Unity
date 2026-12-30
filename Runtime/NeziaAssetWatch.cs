using System;
using System.Collections.Generic;
using Object = UnityEngine.Object;

namespace Nezia.Unity
{
    /// <summary>
    /// アセットがネイティブに作ったものの控え。アセットが <c>OnDisable</c> なしで消えたときに片付けるために、
    /// アセットとは別のオブジェクトに置く。
    /// <para>
    /// <see cref="NeziaAssetWatch"/> の静的な表から参照されるので、Unity のオブジェクトを参照してはいけない
    /// (参照すると、使われなくなったアセットを Unity が外せなくなる)。
    /// </para>
    /// </summary>
    internal abstract class NeziaAssetHandles
    {
        /// <summary><see cref="NeziaAssetWatch"/> の表に載っているか。</summary>
        internal bool Watched;

        /// <summary>ネイティブに残っているものを破棄する。残っていなければ何もしない。</summary>
        internal abstract void Release();
    }

    /// <summary>作ったバスの控え。</summary>
    internal sealed class NeziaBusHandles : NeziaAssetHandles
    {
        private readonly IEnumerable<NeziaBus> _buses;

        /// <param name="buses">今あるバス。片付けるときに読むので、増減する一覧をそのまま渡す。</param>
        internal NeziaBusHandles(IEnumerable<NeziaBus> buses) { _buses = buses; }

        internal override void Release()
        {
            foreach (var bus in _buses) NeziaEngine.ReleaseBusLater(bus);
        }
    }

    /// <summary>
    /// <c>OnDisable</c> が呼ばれずに消えたアセットを見つけ、ネイティブに残ったものを片付ける。
    ///
    /// <para>
    /// <c>AssetBundle.Unload(true)</c> と <c>UnloadAsync(true)</c> (Addressables の解放もこれを使う) は、
    /// <c>ScriptableObject</c> の <c>OnDisable</c> / <c>OnDestroy</c> を呼ばない。通知も無いので、
    /// フレームの末尾で少しずつ調べ、1 つでも見つけたら残りもまとめて片付ける。
    /// </para>
    /// </summary>
    internal static class NeziaAssetWatch
    {
        // 1 フレームで調べる数。アセットが多くても、毎フレームの負荷は一定になる。
        private const int ChecksPerFrame = 32;

        private readonly struct Entry
        {
            // 強く参照すると、使われなくなったアセットを Unity が外せなくなる。
            internal readonly WeakReference<Object> Asset;
            internal readonly NeziaAssetHandles Handles;

            internal Entry(Object asset, NeziaAssetHandles handles)
            {
                Asset = new WeakReference<Object>(asset);
                Handles = handles;
            }

            internal bool IsDestroyed => !Asset.TryGetTarget(out var asset) || asset == null;
        }

        private static readonly List<Entry> s_entries = new();
        private static int s_next;

        /// <summary>アセットがネイティブに何かを作るときに呼ぶ (載っていれば何もしない)。</summary>
        internal static void Watch(Object asset, NeziaAssetHandles handles)
        {
            if (handles.Watched) return;
            handles.Watched = true;
            s_entries.Add(new Entry(asset, handles));
        }

        /// <summary><see cref="NeziaEnginePump"/> がフレームの末尾で呼ぶ。</summary>
        internal static void Update()
        {
            for (int n = Math.Min(ChecksPerFrame, s_entries.Count); n > 0; n--)
            {
                if (s_next >= s_entries.Count) s_next = 0;
                if (s_entries[s_next].IsDestroyed)
                {
                    ReleaseDestroyed();
                    return;
                }
                s_next++;
            }
        }

        /// <summary>消えたアセットをすべて片付ける。1 つ以上あれば <c>true</c>。</summary>
        internal static bool ReleaseDestroyed()
        {
            int kept = 0;
            for (int i = 0; i < s_entries.Count; i++)
            {
                var entry = s_entries[i];
                if (!entry.IsDestroyed)
                {
                    s_entries[kept++] = entry;
                    continue;
                }
                entry.Handles.Watched = false;
                try { entry.Handles.Release(); }
                catch (NeziaException) { /* スクリプトから破棄されていた */ }
            }
            bool any = kept < s_entries.Count;
            s_entries.RemoveRange(kept, s_entries.Count - kept);
            return any;
        }

        /// <summary>エンジンの破棄時に呼ぶ。作ったものはエンジンと一緒に消えている。</summary>
        internal static void Clear()
        {
            foreach (var entry in s_entries) entry.Handles.Watched = false;
            s_entries.Clear();
            s_next = 0;
        }
    }
}
