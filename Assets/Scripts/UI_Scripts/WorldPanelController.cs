using System;
using System.Collections.Generic;
using Cora.Weather;
using Cora.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace Cora.UI
{
    /// <summary>
    /// Контролер лівої панелі параметрів світу (UI Toolkit).
    /// Під час перетягування змінює лише відображуване значення; після відпускання передає його
    /// у <see cref="WorldEvaluationManager"/>. Фон панелі плавно підлаштовується під колір сцени за нею
    /// (<see cref="SetEnvironmentTint"/>, викликається з <see cref="PanelBackdropSampler"/>).
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class WorldPanelController : MonoBehaviour
    {
        [SerializeField] private WorldEvaluationManager world;

        [Header("Слайдери")]
        [Tooltip("Значення ближче до 0, ніж цей поріг, при відпусканні прилипають до 0.")]
        [SerializeField, Range(0f, 0.1f)] private float zeroSnap = 0.02f;

        [Header("Reset")]
        [Tooltip("Значення галочки \"Ask to confirm\" за замовчуванням (потім береться з PlayerPrefs).")]
        [SerializeField] private bool askResetConfirmationByDefault = true;

        [Header("Тон панелі")]
        [Tooltip("Базовий колір фону панелі (альфа — прозорість).")]
        [SerializeField] private Color panelBaseColor = new Color(0.975f, 0.975f, 0.968f, 0.92f);
        [Tooltip("Наскільки сильно колір сцени підмішується до базового.")]
        [SerializeField, Range(0f, 1f)] private float tintStrength = 0.45f;
        [Tooltip("Максимальна насиченість фону — щоб панель не ставала кислотною.")]
        [SerializeField, Range(0f, 1f)] private float maxSaturation = 0.3f;
        [Tooltip("Мінімальна яскравість фону — щоб темний текст лишався читабельним.")]
        [SerializeField, Range(0f, 1f)] private float minBrightness = 0.86f;
        [Tooltip("Швидкість зміни відтінку.")]
        [SerializeField, Min(0.1f)] private float tintSpeed = 2.5f;

        /// <summary>Натиснуто Save.</summary>
        public event Action SaveRequested;
        /// <summary>Натиснуто Load.</summary>
        public event Action LoadRequested;
        /// <summary>Скидання підтверджено і запущено (сюди згодом можна прив'язати Shader Dissolve).</summary>
        public event Action ResetPerformed;

        private const string AskConfirmPrefKey = "Cora.AskResetConfirmation";

        private sealed class AxisView
        {
            public WorldAxis Axis;
            public Slider Slider;
            public Label ValueLabel;
            public VisualElement Fill;
            public bool Dragging;
        }

        private static readonly (WorldAxis axis, string rowName)[] AxisRows =
        {
            (WorldAxis.Size,        "axis-size"),
            (WorldAxis.Climate,     "axis-climate"),
            (WorldAxis.Verticality, "axis-verticality"),
            (WorldAxis.Terrain,     "axis-terrain"),
            (WorldAxis.Humidity,    "axis-humidity"),
            (WorldAxis.SeaLevel,    "axis-sealevel"),
            (WorldAxis.Nature,      "axis-nature"),
            (WorldAxis.Population,  "axis-population"),
            (WorldAxis.Anomaly,     "axis-anomaly"),
            (WorldAxis.Weather,     "axis-weather"),
        };

        private readonly Dictionary<WorldAxis, AxisView> _axes = new Dictionary<WorldAxis, AxisView>();

        private UIDocument _document;
        private VisualElement _root;
        private VisualElement _panel;
        private IntegerField _seedField;
        private Slider _seedJog;          // "джог": точка в центрі, відхилення = швидкість зміни Seed
        private bool _jogHeld;
        private float _jogSeed;           // дробовий seed, що накопичується під час утримання

        [Header("Seed jog")]
        [Tooltip("Скільки seed за секунду при повністю відведеній точці.")]
        [SerializeField, Min(1f)] private float jogMaxRate = 60f;
        [Tooltip("Як швидко точка повертається в центр після відпускання.")]
        [SerializeField, Min(1f)] private float jogReturnSpeed = 14f;
        private Label _statusSeed;
        private Label _statusVector;
        private Button _saveButton, _loadButton, _resetButton, _copyButton, _pasteButton, _randomButton;
        /// <summary>Кругла кнопка «Струс» справа внизу (лише видима погода; накопичення — за повзунком).</summary>
        private Button _shakeButton;
        /// <summary>Годинник (час доби) і компас (напрям сонця) зліва від «Струсу»; знімок — справа.</summary>
        private DialKnob _dialTime, _dialSun;
        private Button _shotButton;
        private Label _shotToast;
        private IVisualElementScheduledItem _shotToastHide;
        private bool _shooting;
        private VisualElement _message;
        private Label _messageText, _messageLocal;
        private IVisualElementScheduledItem _messageHide;
        private Toggle _askConfirmToggle;
        private VisualElement _askConfirmLabel;
        private ResetConfirmDialog _resetDialog;

        // Під час скидання слайдери показують не цільове, а поточне (анімоване) значення —
        // тобто самі "докручуються" до нуля.
        private bool _slidersFollowCurrent;

        private Color _currentPanelColor;
        private Color _targetPanelColor;

        /// <summary>
        /// Прямокутник панелі в нормалізованих координатах екрана (0..1, початок зверху зліва).
        /// Використовується семплером, щоб знати, яку частину кадру панель перекриває.
        /// </summary>
        public Rect PanelRectNormalized
        {
            get
            {
                if (_panel == null || _root == null) return new Rect(0f, 0f, 0.2f, 1f);
                Rect r = _root.worldBound, p = _panel.worldBound;
                if (r.width <= 0f || r.height <= 0f) return new Rect(0f, 0f, 0.2f, 1f);
                return new Rect((p.xMin - r.xMin) / r.width, (p.yMin - r.yMin) / r.height,
                                p.width / r.width, p.height / r.height);
            }
        }

        private void OnEnable()
        {
            _document = GetComponent<UIDocument>();
            if (world == null) world = WorldEvaluationManager.Instance;
            if (world == null) world = FindAnyObjectByType<WorldEvaluationManager>();
            if (world == null)
            {
                Debug.LogError($"[Cora] {nameof(WorldPanelController)}: у сцені немає {nameof(WorldEvaluationManager)}.", this);
                return;
            }

            _root = _document.rootVisualElement;
            _root.pickingMode = PickingMode.Ignore;

            _panel = _root.Q<VisualElement>("control-panel");
            _seedField = _root.Q<IntegerField>("seed-field");
            _seedJog = _root.Q<Slider>("seed-slider");
            _statusSeed = _root.Q<Label>("status-seed");
            _statusVector = _root.Q<Label>("status-vector");
            _saveButton = _root.Q<Button>("btn-save");
            _loadButton = _root.Q<Button>("btn-load");
            _resetButton = _root.Q<Button>("btn-reset");
            _copyButton = _root.Q<Button>("btn-copy");
            _pasteButton = _root.Q<Button>("btn-paste");
            _randomButton = _root.Q<Button>("btn-random");
            _shakeButton = _root.Q<Button>("btn-shake");
            _shotButton = _root.Q<Button>("btn-shot");
            _shotToast = _root.Q<Label>("shot-toast");
            SetupDials();
            _message = _root.Q<VisualElement>("actions-message");
            _messageText = _root.Q<Label>("actions-message-text");
            _messageLocal = _root.Q<Label>("actions-message-local");
            _askConfirmToggle = _root.Q<Toggle>("toggle-confirm");
            _askConfirmLabel = _root.Q<VisualElement>("toggle-confirm-text");

            var modal = _root.Q<VisualElement>("reset-modal");
            if (modal != null)
            {
                _resetDialog = new ResetConfirmDialog(modal);
                _resetDialog.Confirmed += PerformReset;
            }

            if (_askConfirmToggle != null)
            {
                bool ask = PlayerPrefs.GetInt(AskConfirmPrefKey, askResetConfirmationByDefault ? 1 : 0) == 1;
                _askConfirmToggle.SetValueWithoutNotify(ask);
                _askConfirmToggle.RegisterValueChangedCallback(OnAskConfirmChanged);
            }
            // Клік по підпису теж перемикає галочку.
            _askConfirmLabel?.RegisterCallback<ClickEvent>(OnAskConfirmLabelClicked);

            _axes.Clear();
            foreach (var (axis, rowName) in AxisRows)
            {
                var row = _root.Q<VisualElement>(rowName);
                if (row == null)
                {
                    Debug.LogError($"[Cora] У UXML немає елемента '{rowName}'.", this);
                    continue;
                }
                _axes[axis] = BindAxis(axis, row);
            }

            if (_seedField != null)
            {
                _seedField.isDelayed = true;
                _seedField.RegisterValueChangedCallback(OnSeedChanged);
            }
            if (_seedJog != null)
            {
                _seedJog.lowValue = -1f;
                _seedJog.highValue = 1f;
                _seedJog.SetValueWithoutNotify(0f);
                _seedJog.RegisterCallback<PointerDownEvent>(OnJogDown, TrickleDown.TrickleDown);
                _seedJog.RegisterCallback<PointerUpEvent>(OnJogUp, TrickleDown.TrickleDown);
                _seedJog.RegisterCallback<PointerCaptureOutEvent>(OnJogCaptureOut, TrickleDown.TrickleDown);
            }

            if (_saveButton != null) _saveButton.clicked += OnSaveClicked;
            if (_loadButton != null) _loadButton.clicked += OnLoadClicked;
            if (_resetButton != null) _resetButton.clicked += OnResetClicked;
            if (_copyButton != null) _copyButton.clicked += OnCopyClicked;
            if (_pasteButton != null) _pasteButton.clicked += OnPasteClicked;
            if (_randomButton != null) _randomButton.clicked += OnRandomClicked;
            if (_shakeButton != null) _shakeButton.clicked += OnShakeClicked;
            if (_shotButton != null) _shotButton.clicked += OnShotClicked;

            world.TargetStateChanged += OnWorldTargetChanged;
            world.VariablesChanged += OnWorldVariablesChanged;
            world.SeedChanged += OnWorldSeedChanged;
            world.TransitionCompleted += OnWorldTransitionCompleted;

            _slidersFollowCurrent = false;
            _currentPanelColor = _targetPanelColor = panelBaseColor;
            if (_panel != null) _panel.style.backgroundColor = _currentPanelColor;

            SyncFromState(world.TargetState);
            UpdateStatus();
        }

        private void OnDisable()
        {
            if (world != null)
            {
                world.TargetStateChanged -= OnWorldTargetChanged;
                world.VariablesChanged -= OnWorldVariablesChanged;
                world.SeedChanged -= OnWorldSeedChanged;
                world.TransitionCompleted -= OnWorldTransitionCompleted;
            }

            if (_resetDialog != null)
            {
                _resetDialog.Confirmed -= PerformReset;
                _resetDialog.Dispose();
                _resetDialog = null;
            }
            _askConfirmToggle?.UnregisterValueChangedCallback(OnAskConfirmChanged);
            _askConfirmLabel?.UnregisterCallback<ClickEvent>(OnAskConfirmLabelClicked);

            if (_saveButton != null) _saveButton.clicked -= OnSaveClicked;
            if (_loadButton != null) _loadButton.clicked -= OnLoadClicked;
            if (_resetButton != null) _resetButton.clicked -= OnResetClicked;
            if (_copyButton != null) _copyButton.clicked -= OnCopyClicked;
            if (_pasteButton != null) _pasteButton.clicked -= OnPasteClicked;
            if (_randomButton != null) _randomButton.clicked -= OnRandomClicked;
            if (_shakeButton != null) _shakeButton.clicked -= OnShakeClicked;
            if (_shotButton != null) _shotButton.clicked -= OnShotClicked;
            _dialTime?.Dispose(); _dialTime = null;
            _dialSun?.Dispose(); _dialSun = null;
            _seedField?.UnregisterValueChangedCallback(OnSeedChanged);
            if (_seedJog != null)
            {
                _seedJog.UnregisterCallback<PointerDownEvent>(OnJogDown, TrickleDown.TrickleDown);
                _seedJog.UnregisterCallback<PointerUpEvent>(OnJogUp, TrickleDown.TrickleDown);
                _seedJog.UnregisterCallback<PointerCaptureOutEvent>(OnJogCaptureOut, TrickleDown.TrickleDown);
            }
        }

        private AxisView BindAxis(WorldAxis axis, VisualElement row)
        {
            var view = new AxisView
            {
                Axis = axis,
                Slider = row.Q<Slider>(className: "axis__slider"),
                ValueLabel = row.Q<Label>(className: "axis__value"),
            };

            var slider = view.Slider;
            slider.lowValue = -1f;
            slider.highValue = 1f;

            // Біполярна заливка від 0 до значення + мітка нуля всередині трека.
            var tracker = slider.Q<VisualElement>(className: "unity-base-slider__tracker");
            view.Fill = new VisualElement { pickingMode = PickingMode.Ignore };
            view.Fill.AddToClassList("axis__fill");
            var zeroTick = new VisualElement { pickingMode = PickingMode.Ignore };
            zeroTick.AddToClassList("axis__zero-tick");
            tracker.Add(view.Fill);
            tracker.Add(zeroTick);

            // TrickleDown — отримуємо події раніше за внутрішній маніпулятор слайдера.
            slider.RegisterCallback<PointerDownEvent>(_ => BeginDrag(view), TrickleDown.TrickleDown);
            slider.RegisterCallback<PointerUpEvent>(_ => EndDrag(view), TrickleDown.TrickleDown);
            slider.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag(view), TrickleDown.TrickleDown);

            slider.RegisterValueChangedCallback(evt =>
            {
                UpdateAxisVisual(view, evt.newValue);
                if (!view.Dragging) world.SetAxis(axis, SnapValue(axis, evt.newValue)); // клавіатура/геймпад
            });

            return view;
        }

        private void BeginDrag(AxisView view)
        {
            view.Dragging = true;

            // Користувач втрутився під час скидання: решта слайдерів одразу показує ціль (0).
            if (_slidersFollowCurrent)
            {
                _slidersFollowCurrent = false;
                SyncSliders(world.TargetState);
            }
        }

        private void EndDrag(AxisView view)
        {
            if (!view.Dragging) return;
            view.Dragging = false;

            float raw = view.Slider.value;
            float v = SnapValue(view.Axis, raw);
            if (!Mathf.Approximately(v, raw))
            {
                view.Slider.SetValueWithoutNotify(v);
                UpdateAxisVisual(view, v);
            }
            _steps.Clear();      // користувач сам крутить — решту кроків Random / Paste / Load скасовано
            world.SetAxis(view.Axis, v);
        }

        /// <summary>
        /// Size прилипає до цілого числа метрів (40 м — рівно 0),
        /// решта осей — до 0 поблизу центру.
        /// </summary>
        private float SnapValue(WorldAxis axis, float v)
        {
            if (axis == WorldAxis.Size) return ArenaScale.SnapAxis(v);
            return Mathf.Abs(v) < zeroSnap ? 0f : v;
        }

        private static void UpdateAxisVisual(AxisView view, float value)
        {
            if (view.ValueLabel != null)
            {
                view.ValueLabel.text = view.Axis == WorldAxis.Size
                    ? ArenaScale.Format(value)          // "40 × 40 m"
                    : WorldState.FormatValue(value);    // "+0.35"
            }

            float t = Mathf.InverseLerp(-1f, 1f, value);
            view.Fill.style.left = Length.Percent(Mathf.Min(t, 0.5f) * 100f);
            view.Fill.style.width = Length.Percent(Mathf.Abs(t - 0.5f) * 100f);
        }

        private void SyncSliders(WorldState state)
        {
            foreach (var view in _axes.Values)
            {
                if (view.Dragging) continue;
                float v = state[view.Axis];
                view.Slider.SetValueWithoutNotify(v);
                UpdateAxisVisual(view, v);
            }
        }

        private void SyncFromState(WorldState state)
        {
            SyncSliders(state);
            ShowSeed(state.seed);
        }

        private void UpdateStatus()
        {
            var s = world.CurrentState;
            if (_statusSeed != null) _statusSeed.text = $"Seed {s.seed}";
            if (_statusVector != null) _statusVector.text = s.ToString();
        }

        private void OnSeedChanged(ChangeEvent<int> evt)
        {
            int clamped = Mathf.Clamp(evt.newValue, WorldState.MinSeed, WorldState.MaxSeed);
            _steps.Clear();
            ShowSeed(clamped);
            world.SetSeed(clamped);
        }

        // ---------- Джог Seed: точка тримається в центрі; чим далі відвести — тим швидше змінюється Seed ----------

        private void OnJogDown(PointerDownEvent _)
        {
            _jogHeld = true;
            _jogSeed = world.TargetState.seed;
        }

        private void OnJogUp(PointerUpEvent _) => _jogHeld = false;
        private void OnJogCaptureOut(PointerCaptureOutEvent _) => _jogHeld = false;

        private void UpdateSeedJog(float dt)
        {
            if (_seedJog == null) return;
            float v = _seedJog.value;

            if (_jogHeld)
            {
                if (Mathf.Abs(v) < 0.03f) return;                       // мертва зона біля центру
                // Квадратична чутливість: біля центру — по одному, на краю — швидко.
                float rate = Mathf.Sign(v) * v * v * jogMaxRate;
                _jogSeed = Mathf.Clamp(_jogSeed + rate * dt, WorldState.MinSeed, WorldState.MaxSeed);
                int seed = Mathf.RoundToInt(_jogSeed);
                if (seed != world.TargetState.seed)
                {
                    _seedField?.SetValueWithoutNotify(seed);
                    world.SetSeed(seed);
                }
            }
            else if (Mathf.Abs(v) > 0.0001f)
            {
                // Відпустили — точка плавно повертається в центр.
                float k = 1f - Mathf.Exp(-jogReturnSpeed * dt);
                float nv = Mathf.Lerp(v, 0f, k);
                _seedJog.SetValueWithoutNotify(Mathf.Abs(nv) < 0.002f ? 0f : nv);
            }
        }

        private void ShowSeed(int seed)
        {
            _seedField?.SetValueWithoutNotify(seed);
        }

        private void OnWorldTargetChanged(WorldState s)
        {
            if (_slidersFollowCurrent) ShowSeed(s.seed);
            else SyncFromState(s);
        }

        private void OnWorldVariablesChanged(WorldVariables _)
        {
            UpdateStatus();
            if (_slidersFollowCurrent) SyncSliders(world.CurrentState);
        }

        private void OnWorldTransitionCompleted(WorldState _)
        {
            // Наступний крок Random / Paste / Load.
            if (_steps.Count > 0 && RunNextStep()) return;
            if (!_slidersFollowCurrent) return;
            _slidersFollowCurrent = false;
            SyncSliders(world.TargetState);
        }
        private void OnWorldSeedChanged(int seed)
        {
            ShowSeed(seed);
            UpdateStatus();
        }

        // ---------- Copy / Paste / Save / Load / Random ----------

        /// <summary>Поточний набір (цільовий стан, з Seed і ареною) — текстом у буфер обміну.</summary>
        private void OnCopyClicked()
        {
            GUIUtility.systemCopyBuffer = WorldPresetText.Serialize(world.TargetState);
            ShowMessage(false, "Parameters copied to the clipboard.", "Параметри скопійовано в буфер обміну.");
        }

        private void OnPasteClicked()
        {
            string text = GUIUtility.systemCopyBuffer;
            ApplyPresetText(text, "Pasted", "Вставлено");
        }

        private void OnSaveClicked()
        {
            SaveRequested?.Invoke();
            if (!NativeFileDialog.Supported)
            {
                ShowMessage(true, "Saving to a file is not available on this platform.", "Збереження у файл на цій платформі недоступне.");
                return;
            }
            var s = world.TargetState;
            string name = $"cora_seed{s.seed}_{ArenaScale.RoundedSize(s.size)}m";
            string path = NativeFileDialog.SaveFile("Save Cora preset / Зберегти набір", name);
            if (path == null) return;   // скасовано
            try
            {
                System.IO.File.WriteAllText(path, WorldPresetText.Serialize(s), new System.Text.UTF8Encoding(false));
                ShowMessage(false, $"Saved: {System.IO.Path.GetFileName(path)}", $"Збережено: {System.IO.Path.GetFileName(path)}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Cora] Не вдалося зберегти {path}: {e.Message}");
                ShowMessage(true, $"Could not save the file: {e.Message}", "Не вдалося зберегти файл (немає доступу до папки або диск зайнятий).");
            }
        }

        private void OnLoadClicked()
        {
            LoadRequested?.Invoke();
            if (!NativeFileDialog.Supported)
            {
                ShowMessage(true, "Loading from a file is not available on this platform.", "Завантаження з файлу на цій платформі недоступне.");
                return;
            }
            string path = NativeFileDialog.OpenFile("Load Cora preset / Завантажити набір");
            if (path == null) return;
            string text;
            try
            {
                var info = new System.IO.FileInfo(path);
                if (!info.Exists)
                {
                    ShowMessage(true, "The file does not exist.", "Файлу не існує.");
                    return;
                }
                if (info.Length > WorldPresetText.MaxLength)
                {
                    ShowMessage(true, $"The file is too large ({info.Length / 1024} KB) for a Cora preset.", $"Файл завеликий ({info.Length / 1024} КБ) — це не набір параметрів Cora.");
                    return;
                }
                text = System.IO.File.ReadAllText(path);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Cora] Не вдалося прочитати {path}: {e.Message}");
                ShowMessage(true, $"Could not read the file: {e.Message}", "Не вдалося прочитати файл.");
                return;
            }
            ApplyPresetText(text, "Loaded " + System.IO.Path.GetFileName(path), "Завантажено " + System.IO.Path.GetFileName(path));
        }

        /// <summary>Перевірити текст і, якщо все гаразд, плавно перевести світ у цей стан (Seed — одразу).</summary>
        private void ApplyPresetText(string text, string okEn, string okUa)
        {
            var r = WorldPresetText.Parse(text);
            if (!r.ok)
            {
                Debug.LogWarning($"[Cora] Набір параметрів не застосовано: {r.errorLocal}");
                ShowMessage(true, r.error, r.errorLocal);
                return;
            }
            ApplyAnimated(r.state);
            if (r.warnings.Count > 0)
                ShowMessage(false, $"{okEn}; {string.Join(", ", r.warnings)}.", $"{okUa}; {string.Join(", ", r.warningsLocal)}.");
            else
                ShowMessage(false, okEn + ".", okUa + ".");
        }

        /// <summary>
        /// Випадкові значення (крок 0.01) для всіх осей, крім Seed, розміру арени й Anomaly.
        /// Verticality — з перекосом: ~80 % випадків нижче 0.2 (літаючі острови рідше).
        /// </summary>
        private void OnRandomClicked()
        {
            var s = world.TargetState;
            for (int i = 0; i < WorldState.AxisCount; i++)
            {
                var axis = (WorldAxis)i;
                if (axis == WorldAxis.Size || axis == WorldAxis.Anomaly) continue;   // розмір арени й аномалія — як були
                int c = axis == WorldAxis.Verticality
                    ? (UnityEngine.Random.value < 0.8f ? UnityEngine.Random.Range(-100, 20) : UnityEngine.Random.Range(20, 101))
                    : UnityEngine.Random.Range(-100, 101);
                s[axis] = WorldPresetText.Round2(c / 100f);
            }
            ApplyAnimated(s);
        }

        /// <summary>Черга кроків Random / Paste / Load (кожен — цільовий стан; наступний стартує, коли світ доїде).</summary>
        private readonly Queue<WorldState> _steps = new Queue<WorldState>();

        /// <summary>
        /// Як Reset (слайдери їдуть разом зі світом), але в три кроки:
        /// 1) Population → 0 і Nature → −1 (решта як була): поселення й рослинність зникають;
        /// 2) усі інші параметри плавно до нових значень — без сіл і рослин кожен проміжний крок рельєфу
        ///    перебудовується швидко (нема чого планувати й розсіювати);
        /// 3) коли світ сформований — Population і Nature разом до нових значень (обидві змінюють лише план,
        ///    без перебудови рельєфу; разом — одна серія перепланувань замість двох).
        /// Seed змінюється на другому кроці (разом із рельєфом).
        /// </summary>
        private void ApplyAnimated(WorldState state)
        {
            _steps.Clear();
            var cur = world.TargetState;
            var s1 = cur;
            s1.population = 0f;
            s1.nature = -1f;
            var s2 = state;
            s2.population = 0f;
            s2.nature = -1f;
            _steps.Enqueue(s1);
            _steps.Enqueue(s2);
            _steps.Enqueue(state);
            _slidersFollowCurrent = true;
            if (!RunNextStep())
            {
                _slidersFollowCurrent = false;
                SyncSliders(world.TargetState);
            }
            ShowSeed(world.TargetState.seed);
            UpdateStatus();
        }

        /// <summary>Запустити наступний крок, пропускаючи ті, що нічого не змінюють. false — черга вичерпана, світ стоїть.</summary>
        private bool RunNextStep()
        {
            while (_steps.Count > 0)
            {
                var next = _steps.Dequeue();
                world.ApplyState(next, instant: false);
                if (world.IsEvolving) return true;
            }
            return false;
        }

        private void ShowMessage(bool error, string en, string ua)
        {
            if (_message == null) { if (error) Debug.LogWarning("[Cora] " + ua); return; }
            _messageText.text = en;
            _messageLocal.text = ua;
            _messageLocal.style.display = string.IsNullOrEmpty(ua) ? DisplayStyle.None : DisplayStyle.Flex;
            _message.EnableInClassList("actions-message--visible", true);
            _message.EnableInClassList("actions-message--error", error);
            _messageHide?.Pause();
            _messageHide = _message.schedule.Execute(() => _message.EnableInClassList("actions-message--visible", false))
                                   .StartingIn(error ? 9000 : 3500);
        }

        private void OnResetClicked()
        {
            bool ask = _askConfirmToggle == null || _askConfirmToggle.value;
            if (ask && _resetDialog != null) _resetDialog.Open();
            else PerformReset();
        }

        /// <summary>Плавно повертає всі осі в 0 (Seed не змінюється); слайдери їдуть разом зі світом.</summary>
        public void PerformReset()
        {
            _steps.Clear();
            _slidersFollowCurrent = true;
            world.ResetAxes();

            // Світ уже був нейтральним — анімувати нічого.
            if (!world.IsEvolving)
            {
                _slidersFollowCurrent = false;
                SyncSliders(world.TargetState);
            }

            ResetPerformed?.Invoke();
        }

        private void OnAskConfirmChanged(ChangeEvent<bool> evt)
        {
            PlayerPrefs.SetInt(AskConfirmPrefKey, evt.newValue ? 1 : 0);
            PlayerPrefs.Save();
        }

        private void OnAskConfirmLabelClicked(ClickEvent _)
        {
            if (_askConfirmToggle != null) _askConfirmToggle.value = !_askConfirmToggle.value;
        }

        // ---------- Тон панелі ----------

        /// <summary>
        /// Плавно підфарбовує фон панелі під колір сцени за нею.
        /// Насиченість і яскравість обмежуються, щоб текст лишався читабельним.
        /// Слайдери, текст і кнопки не змінюються.
        /// </summary>
        public void SetEnvironmentTint(Color environmentColor)
        {
            Color c = Color.Lerp(panelBaseColor, environmentColor, tintStrength);
            Color.RGBToHSV(c, out float h, out float s, out float v);
            s = Mathf.Min(s, maxSaturation);
            v = Mathf.Max(v, minBrightness);
            c = Color.HSVToRGB(h, s, v);
            c.a = panelBaseColor.a;
            _targetPanelColor = c;
        }

        /// <summary>Повертає панель до базового кольору.</summary>
        public void ClearEnvironmentTint() => _targetPanelColor = panelBaseColor;

        private void OnShakeClicked() => WeatherDirector.Instance?.Shake();

        /// <summary>Поки триває «струс» — кнопка темна й злегка хитається.</summary>
        private void UpdateShakeButton()
        {
            if (_shakeButton == null) return;
            var d = WeatherDirector.Instance;
            float amount = d != null ? d.ShakeAmount : 0f;
            bool active = d != null && d.IsShaking;
            _shakeButton.EnableInClassList("shake-btn--active", active);
            float angle = active ? Mathf.Sin(Time.unscaledTime * 22f) * 9f * amount : 0f;
            _shakeButton.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));
        }

        // ---------- Годинник і компас ----------
        private void SetupDials()
        {
            var timeEl = _root.Q<VisualElement>("dial-time");
            var sunEl = _root.Q<VisualElement>("dial-sun");
            if (timeEl != null)
            {
                // Годинник на 24 год: полудень угорі, північ унизу; крутиться по колу без меж (і вночі).
                _dialTime = new DialKnob(timeEl, DialKnob.Kind.Clock)
                {
                    HandAngle = () =>
                    {
                        var a = AtmosphereDirector.Instance;
                        return a == null ? 0f : ((a.TimeManual ? a.HoursTarget : a.Hours) - 12f) * 15f;
                    },
                    Manual = () => AtmosphereDirector.Instance != null && AtmosphereDirector.Instance.TimeManual,
                    MoonIcon = () =>
                    {
                        var a = AtmosphereDirector.Instance;
                        if (a == null) return false;
                        float h = a.TimeManual ? a.HoursTarget : a.Hours;
                        return h < 6f || h >= 18f;
                    },
                    Dragged = deg => AtmosphereDirector.Instance?.SetHoursManual(12f + deg / 15f),
                    Reset = () => AtmosphereDirector.Instance?.ClearTimeManual(),
                };
            }
            if (sunEl != null)
            {
                // Компас: верх циферблата — куди дивиться камера; стрілка — де сонце; червоний трикутник — північ (+Z).
                _dialSun = new DialKnob(sunEl, DialKnob.Kind.Compass)
                {
                    HandAngle = () =>
                    {
                        var a = AtmosphereDirector.Instance;
                        return a == null ? 0f : Mathf.DeltaAngle(CameraYaw(), a.SunAzimuth);
                    },
                    NorthAngle = () => Mathf.DeltaAngle(CameraYaw(), 0f),
                    Manual = () => AtmosphereDirector.Instance != null && AtmosphereDirector.Instance.SunManual,
                    MoonIcon = () => AtmosphereDirector.Instance != null && AtmosphereDirector.Instance.Night01 >= 0.5f,
                    Dragged = deg => AtmosphereDirector.Instance?.SetSunAzimuth(deg + CameraYaw()),
                    Reset = () => AtmosphereDirector.Instance?.ClearSunManual(),
                };
            }
            var icon = _root.Q<VisualElement>("shot-icon");
            if (icon != null) icon.generateVisualContent += DrawCameraIcon;
        }

        private static float CameraYaw()
        {
            var cam = Camera.main;
            if (cam == null) return 0f;
            Vector3 f = cam.transform.forward;
            if (f.x * f.x + f.z * f.z < 1e-6f) f = cam.transform.up;    // дивиться прямо вниз — за верхом кадру
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        private static void DrawCameraIcon(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            Rect r = ctx.visualElement.contentRect;
            Color ink = new Color32(0x1F, 0x1F, 0x22, 0xFF);
            float w = r.width, h = r.height;
            p.strokeColor = ink;
            p.lineWidth = 1.6f;
            p.lineJoin = LineJoin.Round;
            // Корпус і виступ видошукача.
            p.BeginPath();
            p.MoveTo(new Vector2(2f, h * 0.28f));
            p.LineTo(new Vector2(w * 0.32f, h * 0.28f));
            p.LineTo(new Vector2(w * 0.40f, h * 0.10f));
            p.LineTo(new Vector2(w * 0.60f, h * 0.10f));
            p.LineTo(new Vector2(w * 0.68f, h * 0.28f));
            p.LineTo(new Vector2(w - 2f, h * 0.28f));
            p.LineTo(new Vector2(w - 2f, h - 2f));
            p.LineTo(new Vector2(2f, h - 2f));
            p.ClosePath();
            p.Stroke();
            // Об'єктив.
            p.BeginPath();
            p.Arc(new Vector2(w * 0.5f, h * 0.62f), h * 0.24f, 0f, 360f);
            p.ClosePath();
            p.Stroke();
        }

        // ---------- Знімок ----------
        private void OnShotClicked()
        {
            if (!_shooting) StartCoroutine(TakeScreenshot());
        }

        /// <summary>Знімок діорами без інтерфейсу: ховаємо панелі на кадр, знімаємо після рендеру, зберігаємо PNG.</summary>
        private System.Collections.IEnumerator TakeScreenshot()
        {
            _shooting = true;
            var prev = _root.style.display;
            _root.style.display = DisplayStyle.None;
            yield return null;                                   // кадр без інтерфейсу
            yield return new WaitForEndOfFrame();
            Texture2D tex = null;
            string path = null, error = null;
            try
            {
                tex = ScreenCapture.CaptureScreenshotAsTexture();
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (string.IsNullOrEmpty(dir)) dir = Application.persistentDataPath;
                dir = System.IO.Path.Combine(dir, "Cora");
                System.IO.Directory.CreateDirectory(dir);
                path = System.IO.Path.Combine(dir, $"Cora_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            catch (Exception e)
            {
                error = e.Message;
                Debug.LogWarning("[Cora] Знімок не вдався: " + e);
            }
            finally
            {
                if (tex != null) Destroy(tex);
                _root.style.display = prev;
                _shooting = false;
            }
            ShowShotToast(error == null ? $"Saved / Збережено: {path}" : $"Screenshot failed / Знімок не вдався: {error}");
        }

        private void ShowShotToast(string text)
        {
            if (_shotToast == null) return;
            _shotToast.text = text;
            _shotToast.AddToClassList("shot-toast--visible");
            _shotToastHide?.Pause();
            _shotToastHide = _shotToast.schedule.Execute(() => _shotToast.RemoveFromClassList("shot-toast--visible")).StartingIn(3500);
        }

        private void Update()
        {
            UpdateSeedJog(Time.unscaledDeltaTime);
            UpdateShakeButton();
            _dialTime?.Refresh();
            _dialSun?.Refresh();
            if (_panel == null || ApproximatelyEqual(_currentPanelColor, _targetPanelColor)) return;

            float k = 1f - Mathf.Exp(-tintSpeed * Time.unscaledDeltaTime);
            _currentPanelColor = Color.Lerp(_currentPanelColor, _targetPanelColor, k);
            _panel.style.backgroundColor = _currentPanelColor;
        }

        private static bool ApproximatelyEqual(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 0.001f && Mathf.Abs(a.g - b.g) < 0.001f &&
            Mathf.Abs(a.b - b.b) < 0.001f && Mathf.Abs(a.a - b.a) < 0.001f;
    }
}
