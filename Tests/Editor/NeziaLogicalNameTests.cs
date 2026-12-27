using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Tests
{
    public sealed class NeziaLogicalNameTests
    {
        private const string Dir = "Assets/NeziaLogicalNameTests";

        [SetUp]
        public void SetUp() => AssetDatabase.CreateFolder("Assets", "NeziaLogicalNameTests");

        [TearDown]
        public void TearDown() => AssetDatabase.DeleteAsset(Dir);

        [Test]
        public void LoadedAsset_IsListedUnderItsFileName()
        {
            Create("Player_Jump", null);
            var asset = AssetDatabase.LoadAssetAtPath<NeziaEventAsset>($"{Dir}/Player_Jump.asset");
            Resources.UnloadAsset(asset);
            // 読み込み直したときの OnEnable の時点で、アセット名が使えること。
            asset = AssetDatabase.LoadAssetAtPath<NeziaEventAsset>($"{Dir}/Player_Jump.asset");
            Assert.AreEqual("Player_Jump", asset.LogicalName);
            Assert.AreEqual(NeziaLogicalId.FromName("player_jump").Value, ((INeziaNamedAsset)asset).PendingNameKey);
        }

        [Test]
        public void ExplicitDuplicate_IsReportedOnImport()
        {
            Create("Player_Jump", null);
            LogAssert.Expect(LogType.Warning, new Regex("'.*'.*重複"));
            Create("Other", "player_JUMP");
        }

        [Test]
        public void FindConflicts_GroupsByLogicalId()
        {
            var conflicts = NeziaLogicalNameCheck.FindConflicts(new[]
            {
                new NeziaLogicalNameCheck.Entry("1", "a", false),
                new NeziaLogicalNameCheck.Entry("2", "A", true),
                new NeziaLogicalNameCheck.Entry("3", "b", false),
            }).ToList();
            Assert.AreEqual(1, conflicts.Count);
            CollectionAssert.AreEqual(new[] { "1", "2" }, conflicts[0].Select(e => e.Path));
        }

        [Test]
        public void Drawer_ShowsOnlyUsedFields()
        {
            var e = ScriptableObject.CreateInstance<NeziaEventAsset>();
            try
            {
                e.SetActions(new[]
                {
                    new NeziaEventAction { type = NeziaEventActionType.Play },
                    new NeziaEventAction { type = NeziaEventActionType.Stop },
                    new NeziaEventAction { type = NeziaEventActionType.Notify },
                });
                var actions = new SerializedObject(e).FindProperty("_actions");
                string Shown(int i) => string.Join(",", new NeziaEventActionDrawer()
                    .CreatePropertyGUI(actions.GetArrayElementAtIndex(i)).Children()
                    .Where(c => c.style.display != DisplayStyle.None)
                    .Select(c => ((PropertyField)c).bindingPath.Split('.').Last()));
                Assert.AreEqual("type,sound,delay", Shown(0));
                Assert.AreEqual("type,sound,scope,fade,delay", Shown(1));
                Assert.AreEqual("type,tag,delay", Shown(2));
            }
            finally { Object.DestroyImmediate(e); }
        }

        private static void Create(string file, string logicalName)
        {
            var e = ScriptableObject.CreateInstance<NeziaEventAsset>();
            e.LogicalName = logicalName;
            AssetDatabase.CreateAsset(e, $"{Dir}/{file}.asset");
            AssetDatabase.ImportAsset($"{Dir}/{file}.asset");
        }
    }
}
