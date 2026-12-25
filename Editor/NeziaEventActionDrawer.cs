using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor
{
    /// <summary>
    /// <see cref="NeziaEventAction"/> の描画。選んだ種類で使うフィールドだけを表示する。
    /// </summary>
    [CustomPropertyDrawer(typeof(NeziaEventAction))]
    public sealed class NeziaEventActionDrawer : PropertyDrawer
    {
        private static readonly string[] Fields =
        {
            nameof(NeziaEventAction.sound), nameof(NeziaEventAction.scope),
            nameof(NeziaEventAction.snapshot), nameof(NeziaEventAction.eventAsset),
            nameof(NeziaEventAction.tag), nameof(NeziaEventAction.position),
            nameof(NeziaEventAction.fade), nameof(NeziaEventAction.delay),
        };

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement { style = { marginTop = 2, marginBottom = 4 } };
            var type = property.FindPropertyRelative(nameof(NeziaEventAction.type));
            root.Add(new PropertyField(type));

            var fields = new PropertyField[Fields.Length];
            for (int i = 0; i < Fields.Length; i++)
            {
                fields[i] = new PropertyField(property.FindPropertyRelative(Fields[i])) { style = { marginLeft = 12 } };
                root.Add(fields[i]);
            }

            void Refresh(SerializedProperty p)
            {
                var t = (NeziaEventActionType)p.intValue;
                for (int i = 0; i < Fields.Length; i++)
                    fields[i].style.display = Uses(t, Fields[i]) ? DisplayStyle.Flex : DisplayStyle.None;
            }
            Refresh(type);
            root.TrackPropertyValue(type, Refresh);
            return root;
        }

        internal static bool Uses(NeziaEventActionType type, string field) => field switch
        {
            nameof(NeziaEventAction.sound) => type is NeziaEventActionType.Play or NeziaEventActionType.Stop
                or NeziaEventActionType.Pause or NeziaEventActionType.Resume or NeziaEventActionType.Seek,
            nameof(NeziaEventAction.scope) => type is NeziaEventActionType.Stop
                or NeziaEventActionType.Pause or NeziaEventActionType.Resume,
            nameof(NeziaEventAction.snapshot) => type == NeziaEventActionType.ApplySnapshot,
            nameof(NeziaEventAction.eventAsset) => type == NeziaEventActionType.PostEvent,
            nameof(NeziaEventAction.tag) => type == NeziaEventActionType.Notify,
            nameof(NeziaEventAction.position) => type == NeziaEventActionType.Seek,
            nameof(NeziaEventAction.fade) => type is NeziaEventActionType.Stop or NeziaEventActionType.ApplySnapshot,
            _ => true, // delay
        };
    }
}
