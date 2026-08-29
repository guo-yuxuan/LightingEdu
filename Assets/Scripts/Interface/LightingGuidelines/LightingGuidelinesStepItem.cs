using System;
using UnityEngine;
using UnityEngine.UI;

namespace LightingGuidelines
{
    /// <summary>
    /// One left-side first-level step entry. It displays the step title, mirrors the
    /// JSON "completed" flag into a Toggle, and reports clicks back to the parent view.
    /// </summary>
    public class LightingGuidelinesStepItem : MonoBehaviour
    {
        [SerializeField] private Text _titleText;
        [SerializeField] private Toggle _completedToggle;
        [SerializeField] private Button _button;
        [SerializeField] private Graphic _selectionGraphic;
        [SerializeField] private Color _normalColor = new Color(1f, 1f, 1f, 0.06f);
        [SerializeField] private Color _selectedColor = new Color(0.25f, 0.55f, 1f, 0.35f);

        private int _index;
        private Action<int> _onSelected;
        private Action<int, bool> _onCompletionChanged;

        public void Bind(int index, string title, bool completed, Action<int> onSelected,
                         Action<int, bool> onCompletionChanged, bool completionInteractable)
        {
            EnsureReferences();

            _index = index;
            _onSelected = onSelected;
            _onCompletionChanged = onCompletionChanged;

            if (_titleText != null)
                _titleText.text = string.IsNullOrEmpty(title) ? $"步骤 {index + 1}" : title;

            if (_button != null)
            {
                _button.onClick.RemoveListener(HandleClick);
                _button.onClick.AddListener(HandleClick);
            }

            if (_completedToggle != null)
            {
                _completedToggle.onValueChanged.RemoveListener(HandleToggleChanged);
                _completedToggle.SetIsOnWithoutNotify(completed);
                _completedToggle.interactable = completionInteractable;
                if (completionInteractable)
                    _completedToggle.onValueChanged.AddListener(HandleToggleChanged);
            }

            SetSelected(false);
        }

        public void SetSelected(bool selected)
        {
            EnsureReferences();
            if (_selectionGraphic != null)
                _selectionGraphic.color = selected ? _selectedColor : _normalColor;
        }

        public void SetCompletedFromJson(bool completed)
        {
            EnsureReferences();
            if (_completedToggle != null)
                _completedToggle.SetIsOnWithoutNotify(completed);
        }

        private void HandleClick()
        {
            _onSelected?.Invoke(_index);
        }

        private void HandleToggleChanged(bool value)
        {
            _onCompletionChanged?.Invoke(_index, value);
        }

        private void EnsureReferences()
        {
            if (_button == null) _button = GetComponent<Button>();
            if (_completedToggle == null) _completedToggle = GetComponentInChildren<Toggle>(true);
            if (_titleText == null) _titleText = GetComponentInChildren<Text>(true);
            if (_selectionGraphic == null) _selectionGraphic = GetComponent<Graphic>();
        }
    }
}
