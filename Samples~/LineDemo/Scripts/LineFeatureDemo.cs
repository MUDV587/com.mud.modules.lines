using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using MUD.Modules.Lines;
using MUD.Modules.Lines.Picking;

namespace MUD.Modules.Lines.Samples
{
    /// <summary>
    /// Scene-first line feature demo: one nav entry per feature (or feature class).
    /// All UI is scene-authored; this controller binds serialized references once and mutates them in place.
    /// Each page declares which controls it exposes, so a control only affects the page that owns it.
    /// No runtime UI creation/rebuild, no GetComponent/Find, no AddComponent, no Shader.Find/Resources/TMP_Settings,
    /// no [ExecuteAlways]. See ui-style-layout-eval-reference.md.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LineFeatureDemo : MonoBehaviour
    {
        [Serializable]
        public sealed class DemoPage
        {
            public string id;
            public string title;
            [TextArea(3, 8)] public string description;
            public string[] controls; // ids of ControlRow entries exposed on this page
            public float widthDefault; // pixel width applied when the page is selected (0 = keep current)
            public bool dashDefault; // turns dashes on when the page is selected
            public LineCapabilities requiredCaps; // page is shown only when the backend has all of these
            public LineCapabilities excludedCaps; // page is hidden when the backend has any of these
            public bool unlockedOnly; // hidden in the dedicated backend scenes that lock the backend
        }

        /// <summary>Scene-authored button group: selected state mutates existing Image/TMP colors in place.</summary>
        [Serializable]
        public struct ButtonGroup
        {
            public Button[] buttons;
            public Image[] backgrounds;
            public TMP_Text[] labels;

            public void Apply(int selected)
            {
                if (buttons == null) return;
                for (int i = 0; i < buttons.Length; i++)
                {
                    bool on = i == selected;
                    if (backgrounds != null && i < backgrounds.Length && backgrounds[i] != null) backgrounds[i].color = on ? Grass9 : Slate3;
                    if (labels != null && i < labels.Length && labels[i] != null) labels[i].color = on ? White : Slate12;
                }
            }
        }

        /// <summary>Scene-authored control row, addressed by id so pages can show/hide it.</summary>
        [Serializable]
        public struct ControlRow
        {
            public string id;
            public GameObject root;
        }

        // Radix Slate + Grass (light technical doc) - see ui-style-layout-eval-reference.md
        public static readonly Color Slate1 = new Color(0.984f, 0.988f, 0.992f, 1f);
        public static readonly Color Slate2 = new Color(0.973f, 0.976f, 0.980f, 1f);
        public static readonly Color Slate3 = new Color(0.945f, 0.953f, 0.961f, 1f);
        public static readonly Color Slate4 = new Color(0.925f, 0.933f, 0.941f, 1f);
        public static readonly Color Slate6 = new Color(0.875f, 0.890f, 0.902f, 1f);
        public static readonly Color Slate11 = new Color(0.408f, 0.439f, 0.463f, 1f);
        public static readonly Color Slate12 = new Color(0.067f, 0.094f, 0.110f, 1f);
        public static readonly Color Grass9 = new Color(0.275f, 0.655f, 0.345f, 1f);
        public static readonly Color Grass11 = new Color(0.165f, 0.494f, 0.231f, 1f);
        public static readonly Color White = Color.white;

        // Dark, saturated line colors: readable on the light viewport background.
        private static readonly Color[] UiColors =
        {
            new Color(0.067f, 0.094f, 0.110f, 1f), // Ink
            new Color(0.10f, 0.35f, 0.80f, 1f),    // Blue
            new Color(0.85f, 0.35f, 0.05f, 1f),    // Orange
            new Color(0.10f, 0.50f, 0.20f, 1f),    // Green
            new Color(0.80f, 0.15f, 0.15f, 1f),    // Red
        };

        // ---- serialized, scene-authored references ----
        [Header("Rendering")]
        [SerializeField] private Camera _camera2D;
        [SerializeField] private Camera _camera3D;
        [SerializeField] private GameObject _occluder;
        [SerializeField] private Renderer _occluderRenderer;
        [SerializeField] private Camera _rtCamera;
        [SerializeField] private RawImage _rtImage;
        [SerializeField] private RenderTexture _rt;

        [Header("Info (scene-authored)")]
        [SerializeField] private TextMeshProUGUI _titleText;
        [SerializeField] private TextMeshProUGUI _descText;
        [SerializeField] private TextMeshProUGUI _statsText;
        [SerializeField] private TextMeshProUGUI _pickText;

        [Header("Nav (scene-authored, order == pages)")]
        [SerializeField] private Button[] _navButtons;
        [SerializeField] private Image[] _navImages;
        [SerializeField] private TextMeshProUGUI[] _navLabels;

        [Header("Control rows (scene-authored)")]
        [SerializeField] private ControlRow[] _controlRows;
        [Tooltip("Group headers, index-aligned with ControlGroups; hidden when their group has no visible control.")]
        [SerializeField] private GameObject[] _groupHeaders;

        [Header("Controls (scene-authored, bound once)")]
        [SerializeField] private Slider _widthSlider;
        [SerializeField] private TextMeshProUGUI _widthValue;
        [SerializeField] private ButtonGroup _wModeGroup;
        [SerializeField] private ButtonGroup _capGroup;
        [SerializeField] private ButtonGroup _joinGroup;
        [SerializeField] private Slider _miterSlider;
        [SerializeField] private TextMeshProUGUI _miterValue;
        [SerializeField] private Toggle _dashedToggle;
        [SerializeField] private Slider _dashLenSlider;
        [SerializeField] private TextMeshProUGUI _dashLenValue;
        [SerializeField] private Slider _dashGapSlider;
        [SerializeField] private TextMeshProUGUI _dashGapValue;
        [SerializeField] private Slider _dashOffsetSlider;
        [SerializeField] private TextMeshProUGUI _dashOffsetValue;
        [SerializeField] private ButtonGroup _dashSpaceGroup;
        [SerializeField] private ButtonGroup _colorGroup;
        [SerializeField] private ButtonGroup _backendGroup;
        [SerializeField] private ButtonGroup _pickGroup;
        [SerializeField] private Slider _pickToleranceSlider;
        [SerializeField] private TextMeshProUGUI _pickToleranceValue;
        [SerializeField] private ButtonGroup _resolverGroup;
        [SerializeField] private Toggle _scissorToggle;
        [SerializeField] private Toggle _occluderToggle;
        [SerializeField] private Button _resetButton;

        [Header("Scene defaults")]
        [Tooltip("Backend this scene starts with: 0 VE, 1 CpuMesh, 2 SDF, 3 Compute.")]
        [SerializeField] private int _initialBackend;
        [Tooltip("Locks the backend and hides pages/controls the backend does not support.")]
        [SerializeField] private bool _lockBackend;

        [Header("Retained editing page")]
        [SerializeField] private Button _editAddButton;
        [SerializeField] private Button _editUpdateButton;
        [SerializeField] private Button _editRemoveButton;
        [SerializeField] private Button _editClearButton;

        // ---- state ----
        private readonly List<LineHandle> _handles = new List<LineHandle>();
        private readonly List<LineHandle> _editingHandles = new List<LineHandle>();
        private readonly Dictionary<string, GameObject> _controlLookup = new Dictionary<string, GameObject>();
        private LineRenderSystem _system;
        private CpuScreenPickingProvider _cpuPicker;
        private GpuIdPickingProvider _gpuPicker;
        private int _currentPage = -1;
        private int _editingCounter;
        private float _nextStatsUpdate;

        private float _uiWidthPixel = 3f;
        private float _uiWidthWorld = 0.15f;
        private int _uiWidthMode;
        private bool _syncingWidth;

        // Width is stored per mode: pixels and world units are not comparable.
        private float CurrentWidth => _uiWidthMode == 0 ? _uiWidthPixel : _uiWidthWorld;
        private int _uiCap;
        private int _uiJoin;
        private bool _uiDashed;
        private float _uiDashLen = 12f;
        private float _uiDashGap = 8f;
        private float _uiDashOffset;
        private int _uiDashSpace;
        private int _uiColorIndex;
        private int _uiBackend;
        private bool _uiOccluder = true;
        private float _uiMiterLimit = 4f;
        private int _uiPickMode;
        private float _uiPickTolerance = 8f;
        private int _uiResolver;
        private bool _uiScissor;
        private LineCapabilities _capabilities;

        private static readonly string[] BasicControls = { "Width", "WMode", "Cap", "Color" };

        // Canonical control order. The prefab hierarchy, every scene's _controlRows array and
        // each page's controls list follow it (Reset sits after these, outside the array).
        private static readonly string[] ControlOrder =
        {
            "Width", "WMode", "Cap", "Join", "Miter", "Dash", "DashL", "DashG", "DashO", "DSpace",
            "Color", "Occluder", "Pick", "PickTol", "Scissor", "Edit", "Backend", "Resolver",
        };

        // Controls per group, in canonical order; _groupHeaders is index-aligned with this.
        private static readonly string[][] ControlGroups =
        {
            new[] { "Width", "WMode", "Cap", "Join", "Miter" },
            new[] { "Dash", "DashL", "DashG", "DashO", "DSpace" },
            new[] { "Color", "Occluder" },
            new[] { "Pick", "PickTol", "Scissor", "Edit" },
            new[] { "Backend", "Resolver" },
        };

        private readonly DemoPage[] _pages =
        {
            Page("2d-basic", "2D Basic", "World2D polylines with a pixel-width grid and axes.", BasicControls),
            Page("3d-basic", "3D Basic", "Perspective camera, 3D helix and axes.", BasicControls),
            Page("width", "Pixel vs World Width", "Same lines at different depths: pixel width stays constant, world width shrinks with distance.", new[] { "Width" },
                required: LineCapabilities.PixelWidth | LineCapabilities.WorldWidth),
            Page("caps", "Caps", "Butt / Square / Round caps on short thick lines. The thin ticks mark the exact endpoints.", new[] { "Width", "WMode" }, 24f,
                required: LineCapabilities.PixelWidth),
            Page("joins", "Joins", "Miter / Bevel / Round joins. Lower the miter limit to clamp the miter into a bevel.", new[] { "Width", "WMode", "Miter" }, 16f,
                excluded: LineCapabilities.SdfShape),
            Page("closed", "Closed Polyline", "Closed shapes: join wraps around and dash stays continuous.", new[] { "Width", "WMode", "Join", "Dash", "DashL", "DashG", "DashO", "DSpace" }, 20f),
            Page("local", "Local Space", "LineSpace.Local3D: the same points with and without LocalToWorld.", new[] { "Width", "WMode", "Cap" },
                required: LineCapabilities.LocalTransform),
            Page("dash", "Dash", "Dash length/gap/offset and screen vs world dash space on a curve and a sharp polyline.", new[] { "Width", "WMode", "Cap", "Dash", "DashL", "DashG", "DashO", "DSpace" },
                required: LineCapabilities.DashedLine, dashDefault: true),
            Page("blend", "Blend Modes", "Premultiplied / Straight / Additive / Opaque X shapes on a dark backdrop (top to bottom).", new[] { "Width", "WMode" }),
            Page("depth", "Depth Modes", "Overlay vs DepthTest behind an occluder, and DepthTest in front.", new[] { "Occluder" },
                required: LineCapabilities.DepthTest),
            Page("xray", "XRay", "XRay two-pass: occluded and visible colors.", new[] { "Occluder" },
                required: LineCapabilities.XRay),
            Page("editing", "Retained Editing", "Add / Update / Remove / Clear through LineHandle.", new[] { "Width", "WMode", "Cap", "Edit" }),
            Page("picking", "Picking", "CPU / GPU picking with tolerance and object id mask.", new[] { "Width", "WMode", "Pick", "PickTol" },
                required: LineCapabilities.PickingId),
            Page("scissor", "Scissor", "Screen-space scissor rectangle.", new[] { "Width", "WMode", "Scissor" }),
            Page("backend", "Backend Matrix", "VertexExpansion / CpuMesh / SDF / Compute.", new[] { "Width", "WMode", "Backend" }, unlockedOnly: true),
            Page("resolver", "Resolver Fallback", "Strict vs Fallback when a backend is unsupported.", new[] { "Width", "WMode", "Backend", "Resolver" }, unlockedOnly: true),
            Page("bench", "Benchmark", "500 polylines, rebuild time and draw stats.", new[] { "Width", "WMode", "Cap" }),
            Page("compat", "RT Compat", "Render into a RenderTexture and show it in the UI.", new[] { "Width", "WMode" }),
        };

        private static DemoPage Page(string id, string title, string description, string[] controls, float widthDefault = 0f,
            LineCapabilities required = LineCapabilities.None, LineCapabilities excluded = LineCapabilities.None, bool unlockedOnly = false,
            bool dashDefault = false)
            => new DemoPage
            {
                id = id, title = title, description = description, controls = controls, widthDefault = widthDefault,
                dashDefault = dashDefault, requiredCaps = required, excludedCaps = excluded, unlockedOnly = unlockedOnly,
            };

        private Camera ActiveCamera => _camera3D != null && _camera3D.gameObject.activeSelf ? _camera3D : _camera2D;

        private void OnEnable()
        {
            _system = LineRenderSystem.Default;
            _cpuPicker = new CpuScreenPickingProvider(_system);
            _gpuPicker = new GpuIdPickingProvider(_system);
            _uiBackend = Mathf.Clamp(_initialBackend, 0, 3); // scene decides the starting backend

            if (_rtCamera != null && _rt != null) _rtCamera.targetTexture = _rt;
            if (_rtImage != null && _rt != null) _rtImage.texture = _rt;
            if (_rtImage != null) _rtImage.gameObject.SetActive(false);
            if (_rtCamera != null) _rtCamera.enabled = false;

            _controlLookup.Clear();
            if (_controlRows != null)
                for (int i = 0; i < _controlRows.Length; i++)
                    if (!string.IsNullOrEmpty(_controlRows[i].id) && _controlRows[i].root != null)
                        _controlLookup[_controlRows[i].id] = _controlRows[i].root;

            ReadSceneState();
            BindControlsOnce();
            ApplyPageAvailability();
            SelectPage(_currentPage < 0 ? 0 : _currentPage);
        }

        // Dedicated backend scenes lock the backend; page availability follows its capabilities.
        private void ApplyPageAvailability()
        {
            if (_lockBackend) _uiBackend = Mathf.Clamp(_initialBackend, 0, 3);
            _capabilities = ResolveCapabilities();
            for (int i = 0; i < _pages.Length; i++)
            {
                bool available = PageAvailable(_pages[i]);
                if (_navButtons != null && i < _navButtons.Length && _navButtons[i] != null)
                    _navButtons[i].gameObject.SetActive(available);
            }
        }

        private bool PageAvailable(DemoPage page)
        {
            if (_lockBackend && page.unlockedOnly) return false;
            if ((page.requiredCaps & _capabilities) != page.requiredCaps) return false;
            if ((page.excludedCaps & _capabilities) != 0) return false;
            return true;
        }

        private LineCapabilities ResolveCapabilities()
        {
            if (_system == null) return LineCapabilities.None;
            _system.PreferredStrategy = StrategyForBackend(_lockBackend ? _initialBackend : _uiBackend);
            _system.ResolverMode = _uiResolver == 1 ? ResolverMode.Strict : ResolverMode.Fallback;
            _system.EnsureBackend();
            return _system.Backend != null ? _system.Backend.Capabilities : LineCapabilities.None;
        }

        private static GeometryStrategy StrategyForBackend(int backend) => backend switch
        {
            1 => GeometryStrategy.CpuMesh,
            2 => GeometryStrategy.Sdf2D,
            3 => GeometryStrategy.ComputeExpansion,
            _ => GeometryStrategy.VertexExpansion,
        };

        private void OnDisable()
        {
            ClearLines();
            _gpuPicker?.Dispose();
            _gpuPicker = null;
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextStatsUpdate)
            {
                _nextStatsUpdate = Time.unscaledTime + 0.1f;
                UpdateStats();
            }
            if (Application.isPlaying) HandlePicking();
        }

        private void OnValidate()
        {
            if (_navButtons != null && _navButtons.Length != _pages.Length)
                Debug.LogWarning($"[LineFeatureDemo] {_navButtons.Length} nav buttons for {_pages.Length} pages.", this);
            if (_controlRows == null || _controlRows.Length != ControlOrder.Length) return;
            for (int i = 0; i < ControlOrder.Length; i++)
            {
                if (_controlRows[i].id == ControlOrder[i]) continue;
                Debug.LogWarning($"[LineFeatureDemo] control row {i} is '{_controlRows[i].id}', expected '{ControlOrder[i]}' (canonical order).", this);
                break;
            }
        }

        private void ReadSceneState()
        {
            if (_widthSlider != null) _uiWidthPixel = _widthSlider.value;
            if (_miterSlider != null) _uiMiterLimit = _miterSlider.value;
            if (_dashLenSlider != null) _uiDashLen = _dashLenSlider.value;
            if (_dashGapSlider != null) _uiDashGap = _dashGapSlider.value;
            if (_dashOffsetSlider != null) _uiDashOffset = _dashOffsetSlider.value;
            if (_pickToleranceSlider != null) _uiPickTolerance = _pickToleranceSlider.value;
            if (_dashedToggle != null) _uiDashed = _dashedToggle.isOn;
            if (_occluderToggle != null) _uiOccluder = _occluderToggle.isOn;
            if (_scissorToggle != null) _uiScissor = _scissorToggle.isOn;
        }

        private void BindControlsOnce()
        {
            if (_navButtons != null)
            {
                for (int i = 0; i < _navButtons.Length; i++)
                {
                    int idx = i;
                    _navButtons[i].onClick.RemoveAllListeners();
                    _navButtons[i].onClick.AddListener(() => SelectPage(idx));
                }
            }

            if (_widthSlider != null)
            {
                _widthSlider.onValueChanged.RemoveAllListeners();
                _widthSlider.onValueChanged.AddListener(v =>
                {
                    if (_syncingWidth) return; // ignore value changes caused by min/max clamping
                    if (_uiWidthMode == 0) _uiWidthPixel = v; else _uiWidthWorld = v;
                    SetText(_widthValue, FormatWidth(v));
                    RefreshCurrentPage();
                });
            }
            SyncWidthControl();
            BindSlider(_miterSlider, _miterValue, v => _uiMiterLimit = v);
            BindSlider(_dashLenSlider, _dashLenValue, v => _uiDashLen = v);
            BindSlider(_dashGapSlider, _dashGapValue, v => _uiDashGap = v);
            BindSlider(_dashOffsetSlider, _dashOffsetValue, v => _uiDashOffset = v);
            BindSlider(_pickToleranceSlider, _pickToleranceValue, v => _uiPickTolerance = v, "0");

            if (_dashedToggle != null) { _dashedToggle.onValueChanged.RemoveAllListeners(); _dashedToggle.onValueChanged.AddListener(v => { _uiDashed = v; RefreshCurrentPage(); }); }
            if (_scissorToggle != null) { _scissorToggle.onValueChanged.RemoveAllListeners(); _scissorToggle.onValueChanged.AddListener(v => { _uiScissor = v; RefreshCurrentPage(); }); }
            if (_occluderToggle != null) { _occluderToggle.onValueChanged.RemoveAllListeners(); _occluderToggle.onValueChanged.AddListener(v => { _uiOccluder = v; RefreshCurrentPage(); }); }
            if (_resetButton != null) { _resetButton.onClick.RemoveAllListeners(); _resetButton.onClick.AddListener(() => { ResetUI(); RefreshCurrentPage(); }); }

            BindGroup(_wModeGroup, v => _uiWidthMode = v, () => _uiWidthMode, () => { SyncWidthControl(); RefreshCurrentPage(); });
            BindGroup(_capGroup, v => _uiCap = v, () => _uiCap, RefreshCurrentPage);
            BindGroup(_joinGroup, v => _uiJoin = v, () => _uiJoin, RefreshCurrentPage);
            BindGroup(_dashSpaceGroup, v => _uiDashSpace = v, () => _uiDashSpace, RefreshCurrentPage);
            BindGroup(_colorGroup, v => _uiColorIndex = v, () => _uiColorIndex, RefreshCurrentPage);
            BindGroup(_backendGroup, v => _uiBackend = v, () => _uiBackend, () => { ApplyPageAvailability(); RefreshCurrentPage(); });
            BindGroup(_pickGroup, v => _uiPickMode = v, () => _uiPickMode, () => { });
            BindGroup(_resolverGroup, v => _uiResolver = v, () => _uiResolver, () => { ApplyPageAvailability(); RefreshCurrentPage(); });

            BindButton(_editAddButton, AddEditingLine);
            BindButton(_editUpdateButton, UpdateEditingLine);
            BindButton(_editRemoveButton, RemoveEditingLine);
            BindButton(_editClearButton, ClearEditingLines);
        }

        private void BindSlider(Slider slider, TMP_Text valueLabel, Action<float> set, string format = "0.0")
        {
            if (slider == null) return;
            slider.onValueChanged.RemoveAllListeners();
            slider.onValueChanged.AddListener(v => { set(v); SetText(valueLabel, v.ToString(format)); RefreshCurrentPage(); });
        }

        private static void BindButton(Button button, Action action)
        {
            if (button == null) return;
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => action());
        }

        private void BindGroup(ButtonGroup group, Action<int> set, Func<int> get, Action refresh)
        {
            if (group.buttons == null) return;
            for (int i = 0; i < group.buttons.Length; i++)
            {
                int idx = i;
                group.buttons[i].onClick.RemoveAllListeners();
                group.buttons[i].onClick.AddListener(() => { set(idx); group.Apply(get()); refresh(); });
            }
            group.Apply(get());
        }

        // Keeps the width slider meaningful when switching between pixels and world units.
        private void SyncWidthControl()
        {
            if (_widthSlider == null) return;
            _syncingWidth = true;
            bool pixel = _uiWidthMode == 0;
            _widthSlider.minValue = pixel ? 0.5f : 0.01f;
            _widthSlider.maxValue = pixel ? 40f : 2f;
            _widthSlider.SetValueWithoutNotify(CurrentWidth);
            _syncingWidth = false;
            SetText(_widthValue, FormatWidth(CurrentWidth));
        }

        private string FormatWidth(float width) => width.ToString(_uiWidthMode == 0 ? "0.0" : "0.00");

        private void ResetUI()
        {
            _uiWidthPixel = 3f; _uiWidthWorld = 0.15f; _uiWidthMode = 0; _uiCap = 0; _uiJoin = 0; _uiDashed = false;
            _uiDashLen = 12f; _uiDashGap = 8f; _uiDashOffset = 0f; _uiDashSpace = 0; _uiColorIndex = 0;
            _uiBackend = 0; _uiOccluder = true; _uiMiterLimit = 4f;
            _uiPickMode = 0; _uiPickTolerance = 8f; _uiResolver = 0; _uiScissor = false;

            SyncWidthControl();
            if (_miterSlider != null) _miterSlider.value = _uiMiterLimit;
            if (_dashLenSlider != null) _dashLenSlider.value = _uiDashLen;
            if (_dashGapSlider != null) _dashGapSlider.value = _uiDashGap;
            if (_dashOffsetSlider != null) _dashOffsetSlider.value = _uiDashOffset;
            if (_pickToleranceSlider != null) _pickToleranceSlider.value = _uiPickTolerance;
            if (_dashedToggle != null) _dashedToggle.isOn = _uiDashed;
            if (_occluderToggle != null) _occluderToggle.isOn = _uiOccluder;
            if (_scissorToggle != null) _scissorToggle.isOn = _uiScissor;
            _wModeGroup.Apply(_uiWidthMode);
            _capGroup.Apply(_uiCap);
            _joinGroup.Apply(_uiJoin);
            _dashSpaceGroup.Apply(_uiDashSpace);
            _colorGroup.Apply(_uiColorIndex);
            _backendGroup.Apply(_uiBackend);
            _pickGroup.Apply(_uiPickMode);
            _resolverGroup.Apply(_uiResolver);
        }

        private void RefreshCurrentPage()
        {
            if (_currentPage >= 0) RebuildLinesForPage(_pages[_currentPage].id);
        }

        private void SelectPage(int index)
        {
            if (index < 0 || index >= _pages.Length) return;
            if (!PageAvailable(_pages[index])) return;
            _currentPage = index;
            if (_navButtons != null)
            {
                for (int i = 0; i < _navButtons.Length; i++)
                {
                    bool selected = i == index;
                    if (_navImages != null && i < _navImages.Length && _navImages[i] != null) _navImages[i].color = selected ? Grass9 : Slate3;
                    if (_navLabels != null && i < _navLabels.Length && _navLabels[i] != null) _navLabels[i].color = selected ? White : Slate12;
                }
            }

            var page = _pages[index];
            SetText(_titleText, page.title);
            SetText(_descText, page.description);
            SetText(_pickText, "Play mode: click lines to pick.");
            ApplyPageDefaults(page);
            ApplyControlVisibility(page);
            RebuildLinesForPage(page.id);
        }

        // Pages can carry their own baseline values; the controls then show the real state.
        private void ApplyPageDefaults(DemoPage page)
        {
            if (page.widthDefault > 0f)
            {
                _uiWidthPixel = page.widthDefault;
                if (_uiWidthMode == 0 && _widthSlider != null)
                {
                    _widthSlider.SetValueWithoutNotify(_uiWidthPixel);
                    SetText(_widthValue, FormatWidth(_uiWidthPixel));
                }
            }
            if (page.dashDefault)
            {
                _uiDashed = true;
                if (_dashedToggle != null) _dashedToggle.SetIsOnWithoutNotify(true);
            }
        }

        private void ApplyControlVisibility(DemoPage page)
        {
            foreach (var kv in _controlLookup)
                kv.Value.SetActive(ControlVisibleOnPage(kv.Key, page));

            if (_groupHeaders == null) return;
            for (int g = 0; g < ControlGroups.Length && g < _groupHeaders.Length; g++)
            {
                bool any = false;
                for (int i = 0; i < ControlGroups[g].Length; i++)
                    any |= ControlVisibleOnPage(ControlGroups[g][i], page);
                if (_groupHeaders[g] != null) _groupHeaders[g].SetActive(any);
            }
        }

        private bool ControlVisibleOnPage(string id, DemoPage page)
        {
            if (_lockBackend && id == "Backend") return false;
            return page.controls != null && Array.IndexOf(page.controls, id) >= 0;
        }

        private void RebuildLinesForPage(string id)
        {
            ClearLines();
            _system.PreferredStrategy = StrategyForBackend(_lockBackend ? Mathf.Clamp(_initialBackend, 0, 3) : _uiBackend);
            SetActiveCamera(IsThreeD(id));
            _system.ResolverMode = _uiResolver == 1 ? ResolverMode.Strict : ResolverMode.Fallback;

            var scissorCam = ActiveCamera;
            _system.HasScissorRect = _uiScissor && scissorCam != null;
            if (_system.HasScissorRect)
                _system.ScissorRectPixel = new Rect(scissorCam.pixelWidth * 0.25f, scissorCam.pixelHeight * 0.25f, scissorCam.pixelWidth * 0.5f, scissorCam.pixelHeight * 0.5f);

            switch (id)
            {
                case "2d-basic": Build2DBasic(_system); break;
                case "3d-basic": Build3DBasic(_system); break;
                case "width": BuildWidthModes(_system); break;
                case "caps": BuildCaps(_system); break;
                case "joins": BuildJoins(_system); break;
                case "closed": BuildClosed(_system); break;
                case "local": BuildLocalSpace(_system); break;
                case "dash": BuildDash(_system); break;
                case "blend": BuildBlend(_system); break;
                case "depth": BuildDepth(_system); break;
                case "xray": BuildXRay(_system); break;
                case "editing": BuildEditing(_system); break;
                case "picking": BuildPicking(_system); break;
                case "scissor": BuildScissor(_system); break;
                case "backend": BuildBackendMatrix(_system); break;
                case "resolver": BuildResolver(_system); break;
                case "bench": BuildBench(_system); break;
                case "compat": BuildCompat(_system); break;
            }
        }

        private static bool IsThreeD(string id) => id == "3d-basic" || id == "width" || id == "local";

        private void SetActiveCamera(bool use3D)
        {
            if (_camera2D != null) _camera2D.gameObject.SetActive(!use3D);
            if (_camera3D != null) _camera3D.gameObject.SetActive(use3D);
        }

        // Applies the controls this page exposes.
        private LineStyle WithUI(LineStyle style)
        {
            // new LineStyle { ... } zero-initializes miterLimit; use the default so Miter joins stay miter.
            if (style.miterLimit <= 0f) style.miterLimit = LineStyle.Default.miterLimit;
            var page = _currentPage >= 0 ? _pages[_currentPage] : null;
            if (page?.controls == null) return style;
            foreach (var id in page.controls) ApplyControl(id, ref style);
            return style;
        }

        private void ApplyControl(string id, ref LineStyle style)
        {
            switch (id)
            {
                case "Width": style.width = CurrentWidth; break;
                case "WMode": style.widthMode = _uiWidthMode == 0 ? WidthMode.Pixel : WidthMode.World; break;
                case "Cap": style.capMode = (LineCapMode)_uiCap; break;
                case "Join": style.joinMode = (LineJoinMode)_uiJoin; break;
                case "Miter": style.miterLimit = _uiMiterLimit; break;
                case "Dash":
                    if (_uiDashed) { style.dashLength = _uiDashLen; style.gapLength = _uiDashGap; }
                    else { style.dashLength = 0f; style.gapLength = 0f; }
                    break;
                case "DashL": if (style.dashLength > 0f) style.dashLength = _uiDashLen; break;
                case "DashG": if (style.gapLength > 0f) style.gapLength = _uiDashGap; break;
                case "DashO": style.dashOffset = _uiDashOffset; break;
                case "DSpace": style.dashSpace = _uiDashSpace == 0 ? DashSpace.ScreenPixel : DashSpace.World; break;
                case "Color": style.color = UiColors[Mathf.Clamp(_uiColorIndex, 0, UiColors.Length - 1)]; break;
            }
        }

        private void Add(LineRenderSystem sys, Vector3[] points, LineStyle style, bool closed = false, uint objectId = 0, LineSpace space = LineSpace.World3D)
            => _handles.Add(sys.AddPolyline(new LinePolyline(points, style, space, closed, objectId)));

        // ---------------- pages ----------------

        private void Build2DBasic(LineRenderSystem sys)
        {
            var grid = WithUI(new LineStyle { width = 1.5f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = new Color(0.42f, 0.42f, 0.42f, 1f) });
            for (int i = -5; i <= 5; i++)
            {
                Add(sys, new[] { new Vector3(-5, i, 0), new Vector3(5, i, 0) }, grid, false, 0, LineSpace.World2D);
                Add(sys, new[] { new Vector3(i, -5, 0), new Vector3(i, 5, 0) }, grid, false, 0, LineSpace.World2D);
            }
            var axisX = WithUI(new LineStyle { width = 2.5f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = new Color(0.72f, 0.12f, 0.12f, 1f) });
            var axisY = WithUI(new LineStyle { width = 2.5f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = new Color(0.10f, 0.48f, 0.18f, 1f) });
            Add(sys, new[] { new Vector3(-5, 0, 0), new Vector3(5, 0, 0) }, axisX, false, 0, LineSpace.World2D);
            Add(sys, new[] { new Vector3(0, -5, 0), new Vector3(0, 5, 0) }, axisY, false, 0, LineSpace.World2D);
        }

        private void Build3DBasic(LineRenderSystem sys)
        {
            var helix = new Vector3[160];
            for (int i = 0; i < helix.Length; i++)
            {
                float t = i / (float)(helix.Length - 1);
                float a = t * Mathf.PI * 6f;
                helix[i] = new Vector3(Mathf.Cos(a) * 2f, t * 4f - 2f, Mathf.Sin(a) * 2f);
            }
            Add(sys, helix, WithUI(new LineStyle { width = 3f, widthMode = WidthMode.Pixel, color = UiColors[1] }), false, 0, LineSpace.World3D);

            var axis = WithUI(new LineStyle { width = 2f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = UiColors[0] });
            Add(sys, new[] { Vector3.left * 3, Vector3.right * 3 }, axis, false, 0, LineSpace.World3D);
            Add(sys, new[] { Vector3.up * 3, Vector3.down * 3 }, axis, false, 0, LineSpace.World3D);
            Add(sys, new[] { Vector3.forward * 3, Vector3.back * 3 }, axis, false, 0, LineSpace.World3D);
        }

        private void BuildWidthModes(LineRenderSystem sys)
        {
            // Both groups at once: the pixel line uses the pixel width, the world line the world width.
            for (int i = 0; i < 3; i++)
            {
                float z = i * 4f;
                Add(sys, new[] { new Vector3(-3, 1.5f, z), new Vector3(3, 1.5f, z) },
                    new LineStyle { width = _uiWidthPixel, widthMode = WidthMode.Pixel, color = UiColors[1] }, false, 0, LineSpace.World3D);
                Add(sys, new[] { new Vector3(-3, -1.5f, z), new Vector3(3, -1.5f, z) },
                    new LineStyle { width = _uiWidthWorld, widthMode = WidthMode.World, color = UiColors[2] }, false, 0, LineSpace.World3D);
            }
        }

        private void BuildCaps(LineRenderSystem sys)
        {
            // Short, thick lines so the cap shape is visible; thin ticks mark the exact endpoints.
            var caps = new[] { LineCapMode.Butt, LineCapMode.Square, LineCapMode.Round };
            var tick = new LineStyle { width = 1f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = new Color(0.45f, 0.45f, 0.45f, 1f) };
            for (int i = 0; i < caps.Length; i++)
            {
                float y = 2.5f - i * 2.5f;
                var s = WithUI(new LineStyle { width = 24f, widthMode = WidthMode.Pixel, capMode = caps[i], joinMode = LineJoinMode.Bevel, color = UiColors[i % UiColors.Length] });
                s.capMode = caps[i];
                Add(sys, new[] { new Vector3(-1.5f, y, 0), new Vector3(1.5f, y, 0) }, s, false, 0, LineSpace.World2D);
                Add(sys, new[] { new Vector3(-1.5f, y - 1.2f, 0), new Vector3(-1.5f, y + 1.2f, 0) }, tick, false, 0, LineSpace.World2D);
                Add(sys, new[] { new Vector3(1.5f, y - 1.2f, 0), new Vector3(1.5f, y + 1.2f, 0) }, tick, false, 0, LineSpace.World2D);
            }
        }

        private void BuildJoins(LineRenderSystem sys)
        {
            // Narrow V (miter ratio ~2.2) so Miter / Bevel / Round are clearly different.
            var joins = new[] { LineJoinMode.Miter, LineJoinMode.Bevel, LineJoinMode.Round };
            for (int i = 0; i < joins.Length; i++)
            {
                float y = 2.5f - i * 2.5f;
                var s = WithUI(new LineStyle { width = 18f, widthMode = WidthMode.Pixel, capMode = LineCapMode.Butt, joinMode = joins[i], miterLimit = 10f, color = UiColors[(i % 3) + 1] });
                s.joinMode = joins[i];
                Add(sys, new[] { new Vector3(-0.8f, y, 0), new Vector3(0, y + 1.6f, 0), new Vector3(0.8f, y, 0) }, s, false, 0, LineSpace.World2D);
            }
        }

        private void BuildClosed(LineRenderSystem sys)
        {
            var square = new[] { new Vector3(-4, -4, 0), new Vector3(-1, -4, 0), new Vector3(-1, 2, 0), new Vector3(-4, 2, 0) };
            var star = new[] { new Vector3(2, 2, 0), new Vector3(4, -2, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(4, 3, 0), new Vector3(1, -2, 0) };
            // High miter limit so sharp star points actually spike (the Join control still switches modes).
            var s = WithUI(new LineStyle { width = 8f, widthMode = WidthMode.Pixel, joinMode = LineJoinMode.Round, capMode = LineCapMode.Butt, miterLimit = 10f, color = UiColors[1] });
            Add(sys, square, s, true, 0, LineSpace.World2D);
            var s2 = WithUI(new LineStyle { width = 8f, widthMode = WidthMode.Pixel, joinMode = LineJoinMode.Miter, capMode = LineCapMode.Butt, miterLimit = 10f, color = UiColors[2] });
            Add(sys, star, s2, true, 0, LineSpace.World2D);
        }

        private void BuildLocalSpace(LineRenderSystem sys)
        {
            var points = new[] { new Vector3(-2, -1, 0), new Vector3(0, 1.5f, 0), new Vector3(2, -1, 0) };
            Add(sys, points, WithUI(new LineStyle { width = 6f, widthMode = WidthMode.Pixel, color = UiColors[1] }), false, 1, LineSpace.Local3D);
            var poly = new LinePolyline(points, WithUI(new LineStyle { width = 6f, widthMode = WidthMode.Pixel, color = UiColors[2] }), LineSpace.Local3D);
            poly.LocalToWorld = Matrix4x4.TRS(new Vector3(3, 0, 0), Quaternion.Euler(0, 0, 25f), new Vector3(1.6f, 1.6f, 1f));
            _handles.Add(sys.AddPolyline(poly));
        }

        private void BuildDash(LineRenderSystem sys)
        {
            // Smooth curve and sharp polyline with the same dash settings.
            var curve = new List<Vector3>();
            for (int i = 0; i <= 120; i++)
            {
                float t = i / 120f;
                curve.Add(new Vector3(-5f + t * 10f, 2.5f + Mathf.Sin(t * Mathf.PI * 4f) * 1.5f, 0));
            }
            var zig = new[]
            {
                new Vector3(-5, -1.5f, 0), new Vector3(-3.5f, -3.5f, 0), new Vector3(-2, -1.5f, 0),
                new Vector3(-0.5f, -3.5f, 0), new Vector3(1, -1.5f, 0), new Vector3(2.5f, -3.5f, 0),
                new Vector3(4, -1.5f, 0), new Vector3(5, -3.5f, 0),
            };

            var s = WithUI(new LineStyle { width = 5f, widthMode = WidthMode.Pixel, color = UiColors[2], dashLength = 12f, gapLength = 8f, dashSpace = DashSpace.ScreenPixel });
            Add(sys, curve.ToArray(), s, false, 0, LineSpace.World2D);
            var s2 = s; s2.color = UiColors[1];
            Add(sys, zig, s2, false, 0, LineSpace.World2D);

            var solid = new LineStyle { width = 1.5f, widthMode = WidthMode.Pixel, color = new Color(0.55f, 0.55f, 0.55f, 1f), depthMode = DepthMode.Overlay };
            Add(sys, new[] { new Vector3(-5, -4.5f, 0), new Vector3(5, -4.5f, 0) }, solid, false, 0, LineSpace.World2D);
        }

        private void BuildBlend(LineRenderSystem sys)
        {
            // Dark backdrop first (lower queue) so additive glow / premultiplied darkening / opaque cover are visible.
            var backdrop = new LineStyle
            {
                width = 9f, widthMode = WidthMode.World, depthMode = DepthMode.Overlay,
                blendMode = LineBlendMode.Opaque, color = new Color(0.12f, 0.14f, 0.16f, 1f), renderQueueOffset = -10,
            };
            Add(sys, new[] { new Vector3(-5, 0, 0), new Vector3(5, 0, 0) }, backdrop, false, 0, LineSpace.World2D);

            var modes = new[] { LineBlendMode.PremultipliedAlpha, LineBlendMode.StraightAlpha, LineBlendMode.Additive, LineBlendMode.Opaque };
            for (int i = 0; i < modes.Length; i++)
            {
                var s = WithUI(new LineStyle { width = 14f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = new Color(0.45f, 0.8f, 1f, 0.45f) });
                s.blendMode = modes[i];
                float y = 2.7f - i * 1.8f;
                Add(sys, new[] { new Vector3(-3.5f, y - 0.8f, 0), new Vector3(3.5f, y + 0.8f, 0) }, s, false, 0, LineSpace.World2D);
                Add(sys, new[] { new Vector3(-3.5f, y + 0.8f, 0), new Vector3(3.5f, y - 0.8f, 0) }, s, false, 0, LineSpace.World2D);
            }
        }

        private void BuildDepth(LineRenderSystem sys)
        {
            SetOccluder(Vector3.zero, new Vector3(3f, 2.5f, 2.5f));
            // Same depth behind the occluder: Overlay ignores it, DepthTest is hidden.
            Add(sys, new[] { new Vector3(-4, 1.0f, 2), new Vector3(4, 1.0f, 2) },
                new LineStyle { width = 10f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = UiColors[4] }, false, 0, LineSpace.World3D);
            Add(sys, new[] { new Vector3(-4, 0, 2), new Vector3(4, 0, 2) },
                new LineStyle { width = 10f, widthMode = WidthMode.Pixel, depthMode = DepthMode.DepthTest, color = UiColors[1] }, false, 0, LineSpace.World3D);
            // DepthTest in front of the occluder stays visible.
            Add(sys, new[] { new Vector3(-4, -1.0f, -2), new Vector3(4, -1.0f, -2) },
                new LineStyle { width = 10f, widthMode = WidthMode.Pixel, depthMode = DepthMode.DepthTest, color = UiColors[3] }, false, 0, LineSpace.World3D);
        }

        private void BuildXRay(LineRenderSystem sys)
        {
            SetOccluder(Vector3.zero, new Vector3(3f, 2.5f, 2.5f));
            // Top: XRay sees the occluded part in a different color. Middle: DepthTest simply disappears.
            // color = white so the XRay tints are the final colors (they multiply in the shader).
            var xray = new LineStyle
            {
                width = 10f, widthMode = WidthMode.Pixel, depthMode = DepthMode.XRay, color = Color.white,
                xrayOccludedColor = new Color(0.9f, 0.2f, 0.2f, 0.55f), xrayVisibleColor = UiColors[1],
            };
            Add(sys, new[] { new Vector3(-4, 1.0f, 2), new Vector3(4, 1.0f, 2) }, xray, false, 0, LineSpace.World3D);
            Add(sys, new[] { new Vector3(-4, 0, 2), new Vector3(4, 0, 2) },
                new LineStyle { width = 10f, widthMode = WidthMode.Pixel, depthMode = DepthMode.DepthTest, color = UiColors[3] }, false, 0, LineSpace.World3D);
            // Third line: per-line XRay colors are independent.
            var xray2 = xray;
            xray2.xrayOccludedColor = new Color(0.2f, 0.4f, 0.9f, 0.55f);
            xray2.xrayVisibleColor = UiColors[2];
            Add(sys, new[] { new Vector3(-4, -1.0f, 2), new Vector3(4, -1.0f, 2) }, xray2, false, 0, LineSpace.World3D);
        }

        private void BuildEditing(LineRenderSystem sys)
        {
            _editingHandles.Clear();
            _editingCounter = 0;
            for (int i = 0; i < 3; i++) AddEditingLine();
        }

        private void AddEditingLine()
        {
            int i = _editingCounter++;
            var style = WithUI(LineStyle.Default);
            style.color = Color.HSVToRGB((i * 0.13f) % 1f, 0.6f, 0.45f);
            float y = -2.5f + (i % 5) * 1.2f;
            var handle = _system.AddPolyline(new LinePolyline(
                new[] { new Vector3(-4, y, 0), new Vector3(0, y + 1.2f, 0), new Vector3(4, y, 0) },
                style, LineSpace.World2D, false, (uint)(2000 + i)));
            _editingHandles.Add(handle);
            SetText(_pickText, $"Editing: {_editingHandles.Count} handle(s), last={handle}");
        }

        private void UpdateEditingLine()
        {
            if (_editingHandles.Count == 0) return;
            var handle = _editingHandles[_editingHandles.Count - 1];
            var style = WithUI(LineStyle.Default);
            style.color = Color.HSVToRGB((_editingCounter * 0.13f) % 1f, 0.7f, 0.45f);
            float y = -2.5f + ((_editingCounter++) % 5) * 1.2f;
            _system.UpdatePolyline(handle, new LinePolyline(
                new[] { new Vector3(-4, y, 0), new Vector3(0, y - 1.2f, 0), new Vector3(4, y, 0) },
                style, LineSpace.World2D, false, 0));
            SetText(_pickText, $"Updated {handle}");
        }

        private void RemoveEditingLine()
        {
            if (_editingHandles.Count == 0) return;
            var handle = _editingHandles[_editingHandles.Count - 1];
            _editingHandles.RemoveAt(_editingHandles.Count - 1);
            _system.RemovePolyline(handle);
            SetText(_pickText, $"Removed {handle}, {_editingHandles.Count} left");
        }

        private void ClearEditingLines()
        {
            for (int i = 0; i < _editingHandles.Count; i++) _system.RemovePolyline(_editingHandles[i]);
            _editingHandles.Clear();
            SetText(_pickText, "Editing: cleared");
        }

        private void BuildPicking(LineRenderSystem sys)
        {
            Build2DBasic(sys);
            var p = WithUI(new LineStyle { width = 5f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay, color = UiColors[2] });
            for (int i = 0; i < 5; i++)
            {
                float x = -3 + i * 1.5f;
                Add(sys, new[] { new Vector3(x, -3, 0), new Vector3(x + 0.8f, 3, 0) }, p, false, (uint)(1000 + i), LineSpace.World2D);
            }
        }

        private void BuildScissor(LineRenderSystem sys)
        {
            Build2DBasic(sys);
        }

        private void BuildBackendMatrix(LineRenderSystem sys)
        {
            var s = WithUI(new LineStyle { width = 6f, widthMode = WidthMode.Pixel, joinMode = LineJoinMode.Round, capMode = LineCapMode.Round, color = UiColors[1] });
            Add(sys, new[] { new Vector3(-4, 2, 0), new Vector3(-1, 3, 0), new Vector3(2, 1, 0), new Vector3(4, 2.5f, 0) }, s, false, 0, LineSpace.World2D);
            var d = s; d.color = UiColors[2]; d.dashLength = 10f; d.gapLength = 6f;
            Add(sys, new[] { new Vector3(-4, -1, 0), new Vector3(4, -1, 0) }, d, false, 0, LineSpace.World2D);
            var c = s; c.color = UiColors[4]; c.capMode = LineCapMode.Round;
            Add(sys, new[] { new Vector3(-4, -3, 0), new Vector3(4, -3, 0) }, c, false, 0, LineSpace.World2D);
        }

        private void BuildResolver(LineRenderSystem sys)
        {
            var s = WithUI(new LineStyle { width = 6f, widthMode = WidthMode.Pixel, color = UiColors[3] });
            Add(sys, new[] { new Vector3(-4, 0, 0), new Vector3(4, 0, 0) }, s, false, 0, LineSpace.World2D);
            var d = s; d.color = UiColors[1]; d.dashLength = 12f; d.gapLength = 8f;
            Add(sys, new[] { new Vector3(-4, -2, 0), new Vector3(4, -2, 0) }, d, false, 0, LineSpace.World2D);
        }

        private void BuildBench(LineRenderSystem sys)
        {
            var style = WithUI(new LineStyle { width = 2f, widthMode = WidthMode.Pixel, depthMode = DepthMode.Overlay });
            const int count = 500;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)count;
                float y = -4f + 8f * t;
                float wiggle = Mathf.Sin(t * 20f) * 0.3f;
                var s = style; s.color = Color.Lerp(new Color(0.08f, 0.30f, 0.68f, 1f), new Color(0.78f, 0.16f, 0.06f, 1f), t);
                Add(sys, new[] { new Vector3(-4f + wiggle, y, 0), new Vector3(4f - wiggle, y, 0) }, s, false, 0, LineSpace.World2D);
            }
            sys.RebuildIfDirty();
            WriteBenchmarkReport(sys, count);
        }

        private void WriteBenchmarkReport(LineRenderSystem sys, int lineCount)
        {
            try
            {
                var s = sys.Stats;
                var full = System.IO.Path.Combine(Application.persistentDataPath, "MUD.Modules.Lines.BenchmarkReport.md");
                var text =
                    "# MUD.Modules.Lines Benchmark Report\n\n" +
                    $"- Date: {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
                    $"- Backend: {sys.Backend?.Name} ({sys.PreferredStrategy})\n" +
                    $"- Lines: {lineCount}\n" +
                    $"- Polylines: {s.PolylineCount}\n" +
                    $"- Segments: {s.SegmentCount}\n" +
                    $"- Vertices: {s.VertexCount}\n" +
                    $"- Indices: {s.IndexCount}\n" +
                    $"- Batches: {s.BatchCount}\n" +
                    $"- DrawCalls: {s.DrawCalls}\n" +
                    $"- Rebuilds: {s.RebuildCount}\n" +
                    $"- LastRebuildMs: {s.LastRebuildMs:F3}\n\n" +
                    "## Notes\n\n" +
                    "- Editor smoke benchmark from Demo `Benchmark`.\n" +
                    "- For formal perf validation run on target platforms with Profiler/FrameTiming.\n";
                System.IO.File.WriteAllText(full, text);
                SetText(_pickText, "Benchmark report written:\n" + full);
            }
            catch (System.Exception ex)
            {
                SetText(_pickText, "Benchmark report failed: " + ex.Message);
            }
        }

        private void BuildCompat(LineRenderSystem sys)
        {
            Build2DBasic(sys);
            if (_rtCamera != null) _rtCamera.enabled = true;
            if (_rtImage != null) _rtImage.gameObject.SetActive(true);
        }

        private void HandlePicking()
        {
            if (!Input.GetMouseButtonDown(0)) return;
            var cam = ActiveCamera;
            if (cam == null) return;
            var req = new LinePickRequest { Camera = cam, ScreenPoint = Input.mousePosition, TolerancePixels = _uiPickTolerance };
            ILinePickingProvider picker = _uiPickMode == 1 ? (ILinePickingProvider)_gpuPicker : _cpuPicker;
            if (picker.TryPick(req, out var hit))
                SetText(_pickText, $"[{(_uiPickMode == 1 ? "GPU" : "CPU")}] Hit: objectId={hit.ObjectId} handle={hit.Handle} seg={hit.SegmentIndex} dist={hit.DistancePixels:F1}px");
            else
                SetText(_pickText, $"[{(_uiPickMode == 1 ? "GPU" : "CPU")}] No hit.");
        }

        private void UpdateStats()
        {
            if (_statsText == null || _system == null) return;
            var s = _system.Stats;
            var cam = ActiveCamera;
            string camInfo = cam == null ? "Camera: n/a" : (cam.orthographic
                ? $"Camera: Ortho size={cam.orthographicSize:F1} px={cam.pixelWidth}x{cam.pixelHeight}"
                : $"Camera: Persp fov={cam.fieldOfView:F0} px={cam.pixelWidth}x{cam.pixelHeight}");
            _statsText.text =
                $"Backend: {_system.Backend?.Name} ({_system.PreferredStrategy})\n" +
                $"Polylines: {s.PolylineCount}  Segments: {s.SegmentCount}\n" +
                $"Vertices: {s.VertexCount}  Indices: {s.IndexCount}\n" +
                $"Batches: {s.BatchCount}  Draws: {s.DrawCalls}  Up: {s.UploadedBytes}B  v{_system.Version}\n" +
                $"Rebuilds: {s.RebuildCount}  {s.LastRebuildMs:F2}ms\n" +
                $"{camInfo}\n" +
                $"Style: w={CurrentWidth.ToString(_uiWidthMode == 0 ? "0.0" : "0.00")} {(_uiWidthMode == 0 ? "Px" : "World")} cap={((LineCapMode)_uiCap)} join={((LineJoinMode)_uiJoin)}\n" +
                $"Dash={(_uiDashed ? "On" : "Off")} {(_uiDashSpace == 0 ? "Screen" : "World")} off={_uiDashOffset:0.0}\n" +
                $"pickTol={_uiPickTolerance:0} resolver={((ResolverMode)_uiResolver)} scissor={(_uiScissor ? "On" : "Off")}";
        }

        private void ClearLines()
        {
            _system?.Clear();
            _handles.Clear();
            _editingHandles.Clear();
            if (_occluder != null) _occluder.SetActive(false);
            if (_rtCamera != null) _rtCamera.enabled = false;
            if (_rtImage != null) _rtImage.gameObject.SetActive(false);
        }

        private void SetOccluder(Vector3 position, Vector3 scale)
        {
            if (_occluder == null) return;
            if (!_uiOccluder) { _occluder.SetActive(false); return; }
            _occluder.transform.position = position;
            _occluder.transform.localScale = scale;
            _occluder.SetActive(true);
        }

        private static void SetText(TMP_Text t, string s) { if (t != null) t.text = s; }
    }
}
