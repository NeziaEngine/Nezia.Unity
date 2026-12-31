using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Macros
{
    /// <summary>
    /// Inspector の Macros 欄。意図と強さを選ぶと、エフェクトの並びに計算後の値を書く。
    /// サウンドと Mixer のバスで共通。
    /// </summary>
    internal sealed class NeziaMacroSection<T> : VisualElement where T : class
    {
        private const string Fixed = "固定", Linked = "ゲームの値";

        private readonly Func<List<T>> _effects;
        private readonly Action<Action> _edit;
        private string _shown;
        private readonly bool _bus = typeof(T) == typeof(NeziaMixerAsset.BusEffect);

        /// <param name="effects">編集する並び。無ければ null を返す。</param>
        /// <param name="edit">渡した処理で編集する。Undo・保存・エフェクトの表示の更新を受け持つ。</param>
        internal NeziaMacroSection(Func<List<T>> effects, Action<Action> edit)
        {
            _effects = effects;
            _edit = edit;
            style.flexShrink = 0f;
            style.marginTop = 8f;
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Refresh();
                NeziaMacroLibrary.Load(OnLoaded);
            });
        }

        /// <summary>一覧が届くまでに Inspector が閉じられていたら、編集する対象はもう無い。</summary>
        private void OnLoaded()
        {
            if (panel != null) Refresh();
        }

        internal void Refresh()
        {
            Clear();
            var effects = _effects();
            if (effects == null) return;

            var header = Row();
            var title = new Label("Macros")
            {
                tooltip = "「こもり」「電話越し」などの意図と強さから、エフェクトの設定を作る。",
                style = { flexGrow = 1f, unityFontStyleAndWeight = FontStyle.Bold },
            };
            header.Add(title);
            var add = new Button { text = "+ Macro" };
            add.clicked += () => ShowAddMenu(add);
            add.SetEnabled(NeziaMacroLibrary.All != null);
            header.Add(add);
            Add(header);

            if (NeziaMacroLibrary.Error != null)
            {
                Add(new HelpBox($"マクロを読み込めませんでした。{NeziaMacroLibrary.Error}", HelpBoxMessageType.Warning));
                Add(new Button(() => { NeziaMacroLibrary.Load(OnLoaded, retry: true); Refresh(); }) { text = "もう一度読み込む" });
            }
            var memos = NeziaMacroChain<T>.Memos(effects);
            for (int i = 0; i < memos.Count; i++) Add(MacroRow(i, memos[i]));
            _shown = Signature(memos);
        }

        /// <summary>ほかの操作 (Undo や、リストからの削除) で中身が変わっていたら、作り直す。</summary>
        internal void RefreshIfChanged()
        {
            var effects = _effects();
            if (effects != null && Signature(NeziaMacroChain<T>.Memos(effects)) != _shown) Refresh();
        }

        private static string Signature(List<NeziaMacroMemo> memos) => string.Join("\n", memos.Select(m =>
            $"{m.name}|{m.amount}|{m.linked}|{(m.parameter != null ? m.parameter.GetInstanceID() : 0)}"));

        /// <summary>選べる種類。サウンドには、ボイスに挿せるものだけを出す。</summary>
        internal IEnumerable<NeziaMacro> Choices
            => (NeziaMacroLibrary.All ?? Array.Empty<NeziaMacro>()).Where(m => _bus || m.OnSound);

        private void ShowAddMenu(VisualElement anchor)
        {
            var menu = new GenericDropdownMenu();
            foreach (var m in Choices) menu.AddItem(m.Label, false, () => AddMacro(m));
            menu.DropDown(anchor.worldBound, anchor, DropdownMenuSizeMode.Auto);
        }

        internal void AddMacro(NeziaMacro macro)
        {
            _edit(() => NeziaMacroChain<T>.Add(_effects(), macro));
            Refresh();
        }

        // 控えは Undo などで別のインスタンスになるので、操作のたびに番号で引き直す。
        private VisualElement MacroRow(int index, NeziaMacroMemo memo)
        {
            var macro = NeziaMacroLibrary.Find(memo.name);
            var box = new VisualElement { style = { marginTop = 2f, marginBottom = 4f } };

            var head = Row();
            var choices = Choices.ToList();
            var labels = choices.Select(m => m.Label).ToList();
            string current = macro?.Label ?? memo.name;
            if (!labels.Contains(current)) labels.Insert(0, current);
            var kind = new DropdownField(labels, current) { tooltip = macro?.Description, style = { flexGrow = 1f } };
            kind.RegisterValueChangedCallback(e =>
            {
                var next = choices.Find(m => m.Label == e.newValue);
                if (next != null) Write(index, next, _ => { }, rebuild: true);
            });
            kind.SetEnabled(macro != null);
            head.Add(kind);
            head.Add(new Button(() => Edit(index, NeziaMacroChain<T>.Expand))
            {
                text = "展開",
                tooltip = "普通のエフェクトにして、数値を直接編集できるようにする。音は変わらない。",
            });
            head.Add(new Button(() => Edit(index, NeziaMacroChain<T>.Remove))
            {
                text = "×", style = { width = 24f },
            });
            box.Add(head);

            // 一覧が無い間は計算できないので、つまみは見せるだけにする。
            var body = Row();
            body.SetEnabled(macro != null);
            if (_bus)
            {
                var mode = new DropdownField(new List<string> { Fixed, Linked }, memo.linked ? Linked : Fixed)
                {
                    style = { width = 90f },
                };
                mode.RegisterValueChangedCallback(e =>
                    Write(index, macro, m => m.linked = e.newValue == Linked, rebuild: true));
                body.Add(mode);
            }
            if (_bus && memo.linked) AddLink(body, index, memo, macro);
            else
            {
                var amount = new Slider(_bus ? null : "Amount", 0f, 1f)
                {
                    value = memo.amount, showInputField = true, tooltip = "強さ。0 で元の音、1 で最も強い。",
                    style = { flexGrow = 1f },
                };
                // 0.01 刻みにして、保存する値を読みやすくする。
                amount.RegisterValueChangedCallback(e =>
                {
                    float v = Mathf.Round(e.newValue * 100f) / 100f;
                    amount.SetValueWithoutNotify(v);
                    Write(index, macro, m => m.amount = v, rebuild: false);
                });
                body.Add(amount);
            }
            box.Add(body);
            return box;
        }

        private void AddLink(VisualElement body, int index, NeziaMacroMemo memo, NeziaMacro macro)
        {
            var parameter = new ObjectField
            {
                objectType = typeof(NeziaGameParameter), allowSceneObjects = false, value = memo.parameter,
                style = { flexGrow = 1f, flexBasis = 0f },
            };
            var curve = new CurveField
            {
                value = memo.curve, tooltip = "横軸はパラメータの値、縦軸は強さ (0〜1)。",
                style = { flexGrow = 1f, flexBasis = 0f },
            };
            curve.SetEnabled(memo.parameter != null);
            NeziaParameterCurveField.SetRanges(curve, memo.parameter, (0f, 1f));
            parameter.RegisterValueChangedCallback(e => Write(index, macro, m =>
            {
                var p = m.parameter = e.newValue as NeziaGameParameter;
                if (p != null && m.curve.length == 0)
                    m.curve = AnimationCurve.Linear(p.MinValue, 0f, p.MaxValue, 1f);
            }, rebuild: true));
            // カーブの編集中は欄を作り直さない (編集ウィンドウとのつながりが切れるため)。
            curve.RegisterValueChangedCallback(e => Write(index, macro, m => m.curve = e.newValue, rebuild: false));
            body.Add(parameter);
            body.Add(curve);
        }

        private void Write(int index, NeziaMacro macro, Action<NeziaMacroMemo> change, bool rebuild)
            => Edit(index, (effects, memo) =>
            {
                change(memo);
                NeziaMacroChain<T>.Write(effects, memo, macro);
            }, rebuild);

        private void Edit(int index, Action<List<T>, NeziaMacroMemo> change, bool rebuild = true)
        {
            _edit(() =>
            {
                var effects = _effects();
                var memo = NeziaMacroChain<T>.Memos(effects).ElementAtOrDefault(index);
                if (memo != null) change(effects, memo);
            });
            if (rebuild) Refresh();
            else _shown = Signature(NeziaMacroChain<T>.Memos(_effects()));
        }

        private static VisualElement Row() => new()
        {
            style = { flexDirection = FlexDirection.Row, alignItems = Align.Center },
        };
    }
}
