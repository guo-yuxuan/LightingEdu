using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightingDesign.IO
{
    /// <summary>
    /// Minimal in-app file picker that works inside a VR headset. Android has no
    /// system file dialog that can be launched from an immersive app without
    /// dropping the user out of VR, so this builds a panel on the world-space
    /// canvas at runtime, lists script files found on the device, and returns
    /// the chosen path.
    ///
    /// On Quest, copy .txt files over USB into:
    ///   Internal shared storage/Android/data/&lt;package name&gt;/files/
    /// which is Application.persistentDataPath and needs no storage permission.
    /// </summary>
    public class RuntimeScriptFilePicker : MonoBehaviour
    {
        [Tooltip("Canvas that hosts the picker panel. Empty = first world-space canvas in the scene.")]
        [SerializeField] private Canvas _targetCanvas;
        [Tooltip("Extensions listed when Show() is called without explicit extensions.")]
        [SerializeField] private string[] _extensions = { ".txt", ".md" };
        [Tooltip("Extra absolute folders to scan besides Application.persistentDataPath. " +
                 "Folders that are missing or blocked by scoped storage are skipped silently.")]
        [SerializeField] private string[] _extraDirectories = { "/storage/emulated/0/Download" };

        [Header("Localization")]
        [SerializeField] private string _pickerTitle = "选择剧本文件";
        [SerializeField] private string _filesAvailableHint = "可通过 USB 将剧本复制到：\n{0}";
        [SerializeField] private string _noFilesHint = "未找到剧本文件。\n请通过 USB 连接头显，并将 .txt 文件复制到：\n{0}\n然后点击“刷新”。";
        [SerializeField] private string _refreshButtonText = "刷新";
        [SerializeField] private string _closeButtonText = "关闭";

        private GameObject _panelRoot;
        private RectTransform _listContent;
        private TMP_Text _titleText;
        private TMP_Text _hintText;
        private Action<string> _onPicked;
        private string[] _activeExtensions;
        private float _itemHeight = 48f;

        public bool IsOpen => _panelRoot != null && _panelRoot.activeSelf;

        /// <summary>Applies English labels without changing the picker used by other scenes.</summary>
        public void UseEnglishLocalization()
        {
            _pickerTitle = "Choose Script File";
            _filesAvailableHint = "Script files are available. Device folder:\n{0}";
            _noFilesHint = "No script files found.\nCopy a .txt or .md file to:\n{0}\nThen select Refresh.";
            _refreshButtonText = "Refresh";
            _closeButtonText = "Close";
        }

        public void Show(Action<string> onPicked) => Show(null, onPicked);

        public void Show(string[] extensions, Action<string> onPicked)
        {
            _onPicked = onPicked;
            _activeExtensions = extensions != null && extensions.Length > 0 ? extensions : _extensions;

            if (_panelRoot == null && !BuildPanel())
                return;

            _panelRoot.SetActive(true);
            _panelRoot.transform.SetAsLastSibling();
            RefreshList();
        }

        /// <summary>Shows the same VR-friendly picker configured for local images.</summary>
        public void ShowImages(Action<string> onPicked)
        {
            _pickerTitle = "Choose Local Image";
            _filesAvailableHint = "Select an image below. Device folder:\n{0}";
            _noFilesHint = "No image files found.\nCopy a .png, .jpg, or .jpeg file to:\n{0}\nThen select Refresh.";
            Show(new[] { ".png", ".jpg", ".jpeg" }, onPicked);
        }

        public void Hide()
        {
            if (_panelRoot != null)
                _panelRoot.SetActive(false);
        }

        public void RefreshList()
        {
            if (_listContent == null) return;

            for (int i = _listContent.childCount - 1; i >= 0; i--)
                Destroy(_listContent.GetChild(i).gameObject);

            List<string> files = FindScriptFiles();
            foreach (string file in files)
                AddFileButton(file);

            if (_titleText != null)
                _titleText.text = _pickerTitle;
            _hintText.text = string.Format(
                files.Count > 0 ? _filesAvailableHint : _noFilesHint,
                Application.persistentDataPath);
        }

        private void PickFile(string path)
        {
            Hide();
            _onPicked?.Invoke(path);
        }

        // -------------------------------------------------------------------
        // File discovery
        // -------------------------------------------------------------------
        private List<string> FindScriptFiles()
        {
            var results = new List<string>();
            CollectFiles(Application.persistentDataPath, SearchOption.AllDirectories, results);

            if (_extraDirectories != null)
            {
                foreach (string directory in _extraDirectories)
                    CollectFiles(directory, SearchOption.TopDirectoryOnly, results);
            }

            return results
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void CollectFiles(string directory, SearchOption option, List<string> results)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;

            try
            {
                if (!Directory.Exists(directory)) return;

                results.AddRange(Directory
                    .GetFiles(directory, "*", option)
                    .Where(HasWantedExtension));
            }
            catch
            {
                // Unreadable folder (scoped storage, permissions) — skip it.
            }
        }

        private bool HasWantedExtension(string path)
        {
            return _activeExtensions.Any(ext =>
                path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
        }

        // -------------------------------------------------------------------
        // Runtime-built UI (world-space canvas, XRI ray friendly)
        // -------------------------------------------------------------------
        private bool BuildPanel()
        {
            Canvas canvas = ResolveCanvas();
            if (canvas == null)
            {
                Debug.LogWarning("[ScriptFilePicker] No canvas found in the scene; cannot show the picker.");
                return false;
            }

            var canvasRect = (RectTransform)canvas.transform;
            float panelWidth = Mathf.Max(canvasRect.rect.width * 0.85f, 200f);
            float panelHeight = Mathf.Max(canvasRect.rect.height * 0.85f, 200f);
            _itemHeight = Mathf.Clamp(panelHeight * 0.1f, 24f, 90f);

            // Full-canvas backdrop that swallows rays so the UI behind is not clickable.
            _panelRoot = CreateUiObject("ScriptFilePicker", canvasRect);
            var rootRect = (RectTransform)_panelRoot.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            _panelRoot.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

            var panel = CreateUiObject("Panel", _panelRoot.transform);
            var panelRect = (RectTransform)panel.transform;
            panelRect.sizeDelta = new Vector2(panelWidth, panelHeight);
            panel.AddComponent<Image>().color = new Color(0.09f, 0.1f, 0.13f, 0.98f);

            var layout = panel.AddComponent<VerticalLayoutGroup>();
            int pad = Mathf.RoundToInt(_itemHeight * 0.3f);
            layout.padding = new RectOffset(pad, pad, pad, pad);
            layout.spacing = pad * 0.5f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            _titleText = CreateLabel(panel.transform, _pickerTitle, _itemHeight * 0.5f);
            _titleText.fontStyle = FontStyles.Bold;
            _titleText.alignment = TextAlignmentOptions.Center;
            _titleText.gameObject.AddComponent<LayoutElement>().preferredHeight = _itemHeight * 0.8f;

            _hintText = CreateLabel(panel.transform, "", _itemHeight * 0.28f);
            _hintText.color = new Color(0.65f, 0.72f, 0.85f);
            _hintText.alignment = TextAlignmentOptions.TopLeft;
            _hintText.gameObject.AddComponent<LayoutElement>().preferredHeight = _itemHeight * 1.6f;

            BuildScrollList(panel.transform);
            BuildFooter(panel.transform);
            return true;
        }

        private void BuildScrollList(Transform parent)
        {
            var scrollGo = CreateUiObject("ScrollView", parent);
            scrollGo.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.35f);
            scrollGo.AddComponent<LayoutElement>().flexibleHeight = 1f;
            var scroll = scrollGo.AddComponent<ScrollRect>();

            var viewport = CreateUiObject("Viewport", scrollGo.transform);
            var viewportRect = (RectTransform)viewport.transform;
            viewportRect.anchorMin = Vector2.zero;
            viewportRect.anchorMax = Vector2.one;
            viewportRect.offsetMin = Vector2.zero;
            viewportRect.offsetMax = Vector2.zero;
            viewport.AddComponent<RectMask2D>();

            var content = CreateUiObject("Content", viewport.transform);
            _listContent = (RectTransform)content.transform;
            _listContent.anchorMin = new Vector2(0f, 1f);
            _listContent.anchorMax = Vector2.one;
            _listContent.pivot = new Vector2(0.5f, 1f);
            _listContent.offsetMin = Vector2.zero;
            _listContent.offsetMax = Vector2.zero;

            var contentLayout = content.AddComponent<VerticalLayoutGroup>();
            int pad = Mathf.RoundToInt(_itemHeight * 0.15f);
            contentLayout.padding = new RectOffset(pad, pad, pad, pad);
            contentLayout.spacing = pad;
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = true;
            contentLayout.childForceExpandHeight = false;
            content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = viewportRect;
            scroll.content = _listContent;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 20f;
        }

        private void BuildFooter(Transform parent)
        {
            var footer = CreateUiObject("Footer", parent);
            footer.AddComponent<LayoutElement>().preferredHeight = _itemHeight;

            var row = footer.AddComponent<HorizontalLayoutGroup>();
            row.spacing = _itemHeight * 0.3f;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = true;
            row.childForceExpandHeight = true;

            CreateButton(footer.transform, _refreshButtonText, new Color(0.2f, 0.32f, 0.5f), RefreshList);
            CreateButton(footer.transform, _closeButtonText, new Color(0.4f, 0.22f, 0.24f), Hide);
        }

        private void AddFileButton(string path)
        {
            string fileName = Path.GetFileName(path);
            var button = CreateButton(_listContent, "", new Color(0.2f, 0.24f, 0.3f), () => PickFile(path));
            button.gameObject.AddComponent<LayoutElement>().preferredHeight = _itemHeight;

            var label = button.GetComponentInChildren<TMP_Text>();
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.margin = new Vector4(_itemHeight * 0.3f, 0f, _itemHeight * 0.3f, 0f);
            label.text = $"{fileName}\n<size=55%><color=#9FB0C8>{path}</color></size>";
        }

        private Button CreateButton(Transform parent, string text, Color color, Action onClick)
        {
            var go = CreateUiObject(string.IsNullOrEmpty(text) ? "FileButton" : text, parent);
            var image = go.AddComponent<Image>();
            image.color = Color.white;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.normalColor = color;
            colors.selectedColor = color;
            colors.highlightedColor = Color.Lerp(color, Color.white, 0.25f);
            colors.pressedColor = Color.Lerp(color, Color.black, 0.3f);
            button.colors = colors;
            button.onClick.AddListener(() => onClick());

            var label = CreateLabel(go.transform, text, _itemHeight * 0.35f);
            label.alignment = TextAlignmentOptions.Center;
            var labelRect = label.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;

            return button;
        }

        private static TMP_Text CreateLabel(Transform parent, string text, float fontSize)
        {
            var go = CreateUiObject("Label", parent);
            var label = go.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.color = Color.white;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            return label;
        }

        private static GameObject CreateUiObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            return go;
        }

        private Canvas ResolveCanvas()
        {
            if (_targetCanvas != null) return _targetCanvas;

            foreach (Canvas canvas in FindObjectsOfType<Canvas>())
            {
                if (canvas.isRootCanvas && canvas.renderMode == RenderMode.WorldSpace)
                {
                    _targetCanvas = canvas;
                    return canvas;
                }
            }

            _targetCanvas = FindObjectOfType<Canvas>();
            return _targetCanvas;
        }
    }
}
