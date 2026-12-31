using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Nezia.Unity.Editor
{
    /// <summary>
    /// 名前 (論理 ID) の重複の検査。明示的に設定した <c>logicalName</c> がほかのアセットの名前と
    /// 重なっていれば、アセットの保存・import のときに警告する。アセット名どうしの重なりは、
    /// 名前で呼ばないプロジェクトでは普通に起きるので、メニューからの検査だけで報告する。
    /// </summary>
    internal sealed class NeziaLogicalNameCheck : AssetPostprocessor
    {
        internal readonly struct Entry
        {
            public readonly string Path;
            public readonly string Name;
            public readonly bool Explicit;

            public Entry(string path, string name, bool isExplicit)
            {
                Path = path;
                Name = name;
                Explicit = isExplicit;
            }
        }

        private static void OnPostprocessAllAssets(
            string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            // 明示した名前を持つアセットが変わったときだけ、全体を調べる。
            var changed = new HashSet<uint>();
            foreach (var path in imported)
                if (TryRead(path, out var e) && e.Explicit) changed.Add(NeziaLogicalId.FromName(e.Name).Value);
            if (changed.Count > 0) Report(FindConflicts(Collect()).Where(g => changed.Contains(g.Key)));
        }

        [MenuItem("Tools/Nezia/Check Logical Names")]
        private static void CheckAll()
        {
            // ゲームパラメータの名前は別に扱うので、サウンドや Event と重なってもよい。
            var parameters = AssetDatabase.FindAssets($"t:{nameof(NeziaGameParameter)}")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(path => (path, asset: AssetDatabase.LoadAssetAtPath<NeziaGameParameter>(path)))
                .Where(p => p.asset != null)
                .Select(p => new Entry(p.path, p.asset.LogicalName, p.asset.HasExplicitLogicalName));
            if (Report(FindConflicts(Collect())) + Report(FindConflicts(parameters)) == 0) Debug.Log("[Nezia] 名前の重複はありません。");
        }

        /// <summary>同じ論理 ID になるアセットの組 (名前の重複とハッシュの衝突)。</summary>
        internal static IEnumerable<IGrouping<uint, Entry>> FindConflicts(IEnumerable<Entry> entries)
            => entries.GroupBy(e => NeziaLogicalId.FromName(e.Name).Value).Where(g => g.Skip(1).Any());

        private static int Report(IEnumerable<IGrouping<uint, Entry>> conflicts)
        {
            int n = 0;
            foreach (var g in conflicts)
            {
                n++;
                Debug.LogWarning(
                    $"[Nezia] 名前 '{g.First().Name}' が重複しています (またはハッシュが衝突しています)。" +
                    "logicalName を変えてください:\n" +
                    string.Join("\n", g.Select(e => $"  {e.Path} ('{e.Name}')")),
                    AssetDatabase.LoadMainAssetAtPath(g.First().Path));
            }
            return n;
        }

        private static IEnumerable<Entry> Collect()
        {
            var guids = AssetDatabase.FindAssets($"t:{nameof(NeziaSoundAsset)}")
                .Concat(AssetDatabase.FindAssets($"t:{nameof(NeziaEventAsset)}"))
                .Distinct();
            foreach (var guid in guids)
                if (TryRead(AssetDatabase.GUIDToAssetPath(guid), out var e)) yield return e;
        }

        private static bool TryRead(string path, out Entry entry)
        {
            entry = default;
            var type = AssetDatabase.GetMainAssetTypeAtPath(path);
            if (type == null) return false;
            string explicitName;
            // 音声ファイルは importer の設定から読む (アセット本体は音声データを含むので読み込まない)。
            if (AssetImporter.GetAtPath(path) is NeziaAudioImporter importer)
                explicitName = importer.logicalName;
            else if (typeof(NeziaSoundAsset).IsAssignableFrom(type) || type == typeof(NeziaEventAsset))
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset == null) return false;
                explicitName = asset is INeziaNamedAsset { HasExplicitLogicalName: true } named ? named.LogicalName : null;
            }
            else return false;

            bool isExplicit = !string.IsNullOrEmpty(explicitName);
            entry = new Entry(path, isExplicit ? explicitName : Path.GetFileNameWithoutExtension(path), isExplicit);
            return true;
        }
    }
}
