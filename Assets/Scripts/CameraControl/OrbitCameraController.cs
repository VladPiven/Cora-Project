using System;
using System.Collections.Generic;
using Cora.Meshing;
using Cora.Shape;
using Cora.World;
using UnityEngine;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Cora.CameraControl
{
    /// <summary>
    /// Стан камери для збереження в JSON (Ф-20).
    /// yaw/pitch/distance — достатні для відновлення; position/rotation — довідково, як вимагає ТЗ.
    /// </summary>
    [Serializable]
    public struct OrbitCameraState
    {
        public float yaw;
        public float pitch;
        public float distance;
        public Vector3 position;
        public Quaternion rotation;
    }

    /// <summary>Кнопка миші для обертання.</summary>
    public enum OrbitMouseButton { Left = 0, Right = 1, Middle = 2 }

    /// <summary>
    /// Орбітальна камера навколо Key Object: обертання з затиснутою кнопкою миші (за замовчуванням ЛКМ),
    /// наближення колесом миші. Клік ПКМ по діорамі — нова точка фокусу: ціль миттєво переноситься туди,
    /// камера лишається на місці й лише плавно доводить погляд; після зміни будь-якого параметра світу
    /// ціль плавно повертається в центр, камера зберігає кут і повертає звичну дальність.
    /// Ігнорує ввід, коли курсор над панеллю UI Toolkit. Працює і з новою Input System, і зі старим Input Manager.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class OrbitCameraController : MonoBehaviour
    {
        [Header("Ціль")]
        [Tooltip("Об'єкт, навколо якого обертається камера (Key Object).")]
        [SerializeField] private Transform target;
        [Tooltip("Зміщення точки фокусу відносно цілі.")]
        [SerializeField] private Vector3 targetOffset = new Vector3(0f, 0.5f, 0f);

        [Header("UI")]
        [Tooltip("UIDocument з панеллю. Коли курсор над UI, камера не реагує на кнопку миші та колесо.")]
        [SerializeField] private UIDocument uiDocument;

        [Header("Обертання")]
        [SerializeField] private OrbitMouseButton orbitButton = OrbitMouseButton.Left;
        [Tooltip("Градусів на піксель руху миші.")]
        [SerializeField, Min(0.01f)] private float rotateSensitivity = 0.2f;
        [Tooltip("y — найбільший нахил згори (градуси). x більше не використовується: нижню межу задає Pitch Down Limit.")]
        [SerializeField] private Vector2 pitchLimits = new Vector2(8f, 80f);
        [Tooltip("Наскільки камера може опуститися нижче горизонту, щоб дивитися знизу вгору (градуси, від'ємне).")]
        [SerializeField, Range(-80f, 10f)] private float pitchDownLimit = -40f;
        [SerializeField] private bool invertY;

        [Header("Наближення (для арени 40×40 м)")]
        [SerializeField, Min(0.05f)] private float minDistance = 1.5f;
        [SerializeField, Min(0.1f)] private float maxDistance = 60f;

        [Header("Масштаб арени")]
        [Tooltip("Масштабувати відстань і межі зуму разом із розміром арени (вісь Size).")]
        [SerializeField] private bool scaleWithArena = true;
        [Tooltip("Розмір арени, для якого задані min/max відстані, м.")]
        [SerializeField, Min(1f)] private float referenceArenaSize = ArenaScale.NeutralSize;
        [Tooltip("Мінімальна відстань не масштабується нижче цього значення, м.")]
        [SerializeField, Min(0.05f)] private float absoluteMinDistance = 0.5f;
        [Tooltip("Частка відстані, яку змінює один крок колеса.")]
        [SerializeField, Range(0.01f, 0.5f)] private float zoomStep = 0.12f;

        [Header("Згладжування")]
        [SerializeField, Min(0.1f)] private float rotationSharpness = 12f;
        [SerializeField, Min(0.1f)] private float zoomSharpness = 10f;

        [Header("Фокус по ПКМ")]
        [Tooltip("Клік правою кнопкою по діорамі переносить ціль у цю точку.")]
        [SerializeField] private bool clickToFocus = true;
        [Tooltip("За скільки секунд камера (не зрушивши з місця) доводить погляд на нову ціль.")]
        [SerializeField, Min(0.01f)] private float focusAimTime = 0.35f;
        [Tooltip("За скільки секунд ціль повертається в центр після зміни параметрів світу.")]
        [SerializeField, Min(0.05f)] private float returnTime = 0.9f;
        [Tooltip("Меші, по яких можна клікати. Порожньо — діорама й вода знаходяться самі.")]
        [SerializeField] private MeshFilter[] pickMeshes;

        private float _yaw, _pitch, _distance;
        private float _targetYaw, _targetPitch, _targetDistance;
        private bool _orbiting;
        private Vector2 _lastMousePos;
        private bool _initialized;
        private float _arenaScale = 1f;
        private WorldEvaluationManager _world;

        // Фокус ПКМ.
        private Vector3 _home;               // звичне місце цілі (центр)
        private bool _focused, _returning;
        private float _returnT;
        private Vector3 _returnFrom;
        private float _homeDistanceNorm;     // дальність до фокусу, поділена на масштаб арени
        private Quaternion _aimFrom;
        private float _aimT = 1f;
        private bool _rmbDown;
        private Vector2 _rmbDownPos;
        private float _rmbDownTime;
        private readonly List<Vector3> _pickVerts = new List<Vector3>();
        private readonly List<int> _pickTris = new List<int>();
        private SurfaceSnap _snap;           // тримає ціль на поверхні; під час фокусу призупиняється

        private float PitchMin => Mathf.Min(pitchDownLimit, pitchLimits.y);
        private float PitchMax => pitchLimits.y;

        private float MinDist => Mathf.Max(absoluteMinDistance, minDistance * _arenaScale);
        private float MaxDist => Mathf.Max(MinDist, maxDistance * _arenaScale);

        private Vector3 Pivot => (target != null ? target.position : Vector3.zero) + targetOffset;

        /// <summary>Точка фокуса (куб, навколо якого обертається камера) — для Depth of Field.</summary>
        public Vector3 FocusPoint => Pivot;

        /// <summary>Ціль обертання.</summary>
        public Transform Target
        {
            get => target;
            set => target = value;
        }

        private void Start()
        {
            _world = WorldEvaluationManager.Instance;
            if (_world != null && scaleWithArena)
            {
                _arenaScale = _world.Get(WorldVars.ArenaSize) / referenceArenaSize;
                if (_arenaScale <= 0f) _arenaScale = 1f;
                _world.VariablesChanged += OnWorldVariablesChanged;
            }
            if (_world != null)
            {
                _world.TargetStateChanged += OnWorldParamsChanged;
                _world.SeedChanged += OnWorldSeedChanged;
                _lastState = _world.TargetState;
            }
            if (target != null)
            {
                _home = target.position;
                _snap = target.GetComponent<SurfaceSnap>();
            }
            InitFromTransform();
        }

        private void OnDestroy()
        {
            if (_world != null)
            {
                _world.VariablesChanged -= OnWorldVariablesChanged;
                _world.TargetStateChanged -= OnWorldParamsChanged;
                _world.SeedChanged -= OnWorldSeedChanged;
            }
        }

        private WorldState _lastState;

        /// <summary>Змінився будь-який параметр, крім погоди, — ціль повертається в центр (погода фокус не скидає).</summary>
        private void OnWorldParamsChanged(WorldState s)
        {
            var prev = _lastState;
            _lastState = s;
            bool onlyWeather = s.seed == prev.seed;
            for (int i = 0; i < WorldState.AxisCount && onlyWeather; i++)
            {
                var axis = (WorldAxis)i;
                if (axis == WorldAxis.Weather) continue;
                if (Mathf.Abs(s[axis] - prev[axis]) > 1e-5f) onlyWeather = false;
            }
            if (!onlyWeather) ReturnHome();
        }
        private void OnWorldSeedChanged(int seed)
        {
            _lastState.seed = seed;
            ReturnHome();
        }

        /// <summary>
        /// Ціль плавно їде назад у центр; кут камери не змінюється, дальність — та, що була до фокусу
        /// (з поправкою на розмір арени), нахил повертається в звичні межі.
        /// </summary>
        public void ReturnHome()
        {
            if (!_focused || target == null) return;
            _focused = false;
            _returning = true;
            _returnT = 0f;
            _returnFrom = target.position;
            _targetDistance = Mathf.Clamp(_homeDistanceNorm * _arenaScale, MinDist, MaxDist);
            _targetPitch = Mathf.Clamp(_targetPitch, PitchMin, PitchMax);
        }

        /// <summary>
        /// Нова точка фокусу: ціль миттєво переноситься в точку, камера лишається на місці
        /// (кут і дальність перераховуються від її поточного положення), погляд доводиться плавно.
        /// </summary>
        public void FocusOn(Vector3 point)
        {
            if (target == null) return;
            if (!_focused && !_returning) _homeDistanceNorm = _targetDistance / Mathf.Max(_arenaScale, 1e-4f);
            Vector3 camPos = transform.position;
            _aimFrom = transform.rotation;
            _aimT = 0f;
            if (_snap != null) _snap.Suspend();   // інакше SurfaceSnap тягне висоту назад до поверхні в старій точці
            target.position = point;
            _focused = true;
            _returning = false;

            Vector3 offset = camPos - Pivot;
            float dist = Mathf.Max(offset.magnitude, absoluteMinDistance);
            Vector3 euler = Quaternion.LookRotation(-offset.normalized, Vector3.up).eulerAngles;
            // Кут — з поточного положення камери; кути не «перекручуємо» відносно попередніх значень.
            float yaw = euler.y;
            yaw = _targetYaw + Mathf.DeltaAngle(_targetYaw, yaw);
            _yaw = _targetYaw = yaw;
            _pitch = _targetPitch = Mathf.Clamp(NormalizeAngle(euler.x), -85f, 85f);
            _distance = _targetDistance = dist;
        }

        /// <summary>
        /// Коли арена росте/зменшується, камера віддаляється/наближається пропорційно,
        /// тож кадр лишається тим самим. Під час переходу це відбувається плавно, щокадрово.
        /// </summary>
        private void OnWorldVariablesChanged(WorldVariables vars)
        {
            if (!scaleWithArena || !vars.HasChanged(WorldVars.ArenaSize)) return;

            float newScale = vars[WorldVars.ArenaSize] / referenceArenaSize;
            if (newScale <= 0f) return;

            float ratio = newScale / _arenaScale;
            _arenaScale = newScale;

            _targetDistance = Mathf.Clamp(_targetDistance * ratio, MinDist, MaxDist);
            _distance = Mathf.Clamp(_distance * ratio, MinDist, MaxDist);
        }

        /// <summary>Зчитує початкові yaw/pitch/distance з поточного розташування камери в сцені.</summary>
        public void InitFromTransform()
        {
            Vector3 offset = transform.position - Pivot;
            float dist = offset.magnitude;
            if (dist < 0.01f)
            {
                dist = (MinDist + MaxDist) * 0.5f;
                offset = new Vector3(0f, 0.5f, -1f).normalized * dist;
            }

            Vector3 euler = Quaternion.LookRotation(-offset.normalized, Vector3.up).eulerAngles;
            _yaw = _targetYaw = euler.y;
            _pitch = _targetPitch = Mathf.Clamp(NormalizeAngle(euler.x), PitchMin, PitchMax);
            _distance = _targetDistance = Mathf.Clamp(dist, MinDist, MaxDist);
            _initialized = true;
            ApplyTransform();
        }

        private void LateUpdate()
        {
            if (!_initialized) InitFromTransform();

            float dt = Time.unscaledDeltaTime;
            // Ціль хтось інший пересунув, поки фокусу немає — це й є новий «центр».
            if (target != null && !_focused && !_returning) _home = target.position;
            if (_returning && target != null)
            {
                _returnT = Mathf.Min(1f, _returnT + dt / returnTime);
                float e = Mathf.SmoothStep(0f, 1f, _returnT);
                // Висота «дому» — з SurfaceSnap: світ міг змінитися, і поверхня в центрі тепер інша.
                float homeY = _snap != null && _snap.HasTarget ? _snap.TargetY : _home.y;
                Vector3 p = Vector3.Lerp(_returnFrom, _home, e);
                p.y = Mathf.Lerp(_returnFrom.y, homeY, e);
                target.position = p;
                if (_returnT >= 1f)
                {
                    _returning = false;
                    if (_snap != null) _snap.Resume();
                }
            }

            HandleInput();

            float kRot = 1f - Mathf.Exp(-rotationSharpness * dt);
            float kZoom = 1f - Mathf.Exp(-zoomSharpness * dt);

            _yaw = Mathf.Lerp(_yaw, _targetYaw, kRot);
            _pitch = Mathf.Lerp(_pitch, _targetPitch, kRot);
            _distance = Mathf.Lerp(_distance, _targetDistance, kZoom);

            ApplyTransform();
        }

        private void HandleInput()
        {
            ReadMouse(out Vector2 pos, out bool btnDown, out bool btnHeld, out Vector2 delta, out float scroll);
            HandleFocusClick(pos);

            // Обертання починається лише якщо кнопку натиснули НЕ над панеллю,
            // тож перетягування слайдера камеру не крутить.
            if (btnDown && !IsPointerOverUI(pos)) _orbiting = true;
            if (!btnHeld) _orbiting = false;

            if (_orbiting)
            {
                _targetYaw += delta.x * rotateSensitivity;
                float p0 = _targetPitch;
                _targetPitch += delta.y * rotateSensitivity * (invertY ? 1f : -1f);
                // Після фокусу нахил може бути поза звичними межами — тоді камера сама туди не стрибає,
                // а межі діють лише в бік повернення.
                _targetPitch = Mathf.Clamp(_targetPitch, Mathf.Min(PitchMin, p0), Mathf.Max(PitchMax, p0));
            }

            if (Mathf.Abs(scroll) > 0.01f && !IsPointerOverUI(pos))
            {
                // Один "клік" колеса = один крок, незалежно від того, як платформа масштабує scroll.
                float steps = Mathf.Sign(scroll);
                float d0 = _targetDistance;
                _targetDistance *= Mathf.Pow(1f + zoomStep, -steps);
                _targetDistance = Mathf.Clamp(_targetDistance, Mathf.Min(MinDist, d0), Mathf.Max(MaxDist, d0));
            }
        }

        /// <summary>ПКМ натиснули й відпустили майже на місці (не перетягування) — фокус на точку під курсором.</summary>
        private void HandleFocusClick(Vector2 pos)
        {
            if (!clickToFocus || target == null) return;
            ReadRightButton(out bool down, out bool held);
            if (down)
            {
                _rmbDown = !IsPointerOverUI(pos);
                _rmbDownPos = pos;
                _rmbDownTime = Time.unscaledTime;
            }
            if (_rmbDown && !held)
            {
                _rmbDown = false;
                bool click = (pos - _rmbDownPos).sqrMagnitude < 36f && Time.unscaledTime - _rmbDownTime < 0.4f;
                if (click && PickPoint(pos, out Vector3 hit)) FocusOn(hit);
            }
        }

        private void ReadRightButton(out bool down, out bool held)
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            down = mouse != null && mouse.rightButton.wasPressedThisFrame;
            held = mouse != null && mouse.rightButton.isPressed;
#else
            down = Input.GetMouseButtonDown(1);
            held = Input.GetMouseButton(1);
#endif
        }

        /// <summary>Точка діорами (або води) під курсором: промінь проти трикутників мешів (колайдерів у сцені немає).</summary>
        private bool PickPoint(Vector2 screenPos, out Vector3 hit)
        {
            hit = default;
            var cam = GetComponent<Camera>();
            Ray ray = cam.ScreenPointToRay(screenPos);
            float best = float.MaxValue;
            // Закрита печера: поверхня над залою розчинена в шейдері — клік іде крізь неї, на дно печери.
            var reactor = DioramaMeshReactor.Instance != null ? DioramaMeshReactor.Instance : FindAnyObjectByType<DioramaMeshReactor>();
            bool caveClosed = _world != null && _world.Get(ShapeVars.CaveClosed) > 0.5f && reactor != null && reactor.HasMesh;
            var shape = caveClosed ? reactor.CurrentShape : default;
            foreach (var mf in PickTargets())
            {
                if (mf == null || mf.sharedMesh == null || !mf.gameObject.activeInHierarchy) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                var mesh = mf.sharedMesh;
                Transform tr = mf.transform;
                Vector3 o = tr.InverseTransformPoint(ray.origin);
                Vector3 d = tr.InverseTransformDirection(ray.direction);
                if (!mesh.bounds.IntersectRay(new Ray(o, d), out float boxT)) continue;
                bool isDiorama = reactor != null && mf.gameObject == reactor.gameObject;
                if (!mesh.isReadable)
                {
                    // Імпортована модель без Read/Write: беремо її габаритну коробку (для будівель цього досить).
                    if (boxT < 0.05f) continue;            // камера всередині коробки — не рахуємо
                    Vector3 wb = tr.TransformPoint(o + d.normalized * boxT);
                    float db = (wb - ray.origin).sqrMagnitude;
                    if (db < best) { best = db; hit = wb; }
                    continue;
                }
                mesh.GetVertices(_pickVerts);
                for (int sm = 0; sm < mesh.subMeshCount; sm++)
                {
                    if (mesh.GetTopology(sm) != MeshTopology.Triangles) continue;
                    mesh.GetTriangles(_pickTris, sm);
                    for (int i = 0; i + 2 < _pickTris.Count; i += 3)
                    {
                        if (!RayTriangle(o, d, _pickVerts[_pickTris[i]], _pickVerts[_pickTris[i + 1]], _pickVerts[_pickTris[i + 2]], out float t)) continue;
                        Vector3 w = tr.TransformPoint(o + d * t);
                        if (caveClosed && isDiorama && shape.OverCaveMask(new Unity.Mathematics.float3(w.x, w.y, w.z)) > 0.5f) continue;
                        float dist = (w - ray.origin).sqrMagnitude;
                        if (dist < best) { best = dist; hit = w; }
                    }
                }
            }
            return best < float.MaxValue;
        }

        private IEnumerable<MeshFilter> PickTargets()
        {
            if (pickMeshes != null && pickMeshes.Length > 0)
            {
                foreach (var m in pickMeshes) yield return m;
                yield break;
            }
            // Усе видиме в сцені: діорама, вода, будівлі, споруди, заглушки. Крім самої цілі й променів маяка.
            foreach (var mf in FindObjectsByType<MeshFilter>())
            {
                if (target != null && mf.transform.IsChildOf(target)) continue;
                string n = mf.gameObject.name;
                if (n == "cone" || n == "halo" || n == "beam_a" || n == "beam_b") continue;
                yield return mf;
            }
        }

        /// <summary>Möller–Trumbore, з обох боків трикутника.</summary>
        private static bool RayTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0f;
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-9f) return false;
            float inv = 1f / det;
            Vector3 s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, q) * inv;
            return t > 1e-4f;
        }

        private void ReadMouse(out Vector2 pos, out bool btnDown, out bool btnHeld, out Vector2 delta, out float scroll)
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            if (mouse == null)
            {
                pos = default; btnDown = btnHeld = false; delta = default; scroll = 0f;
                return;
            }
            var button = orbitButton == OrbitMouseButton.Left ? mouse.leftButton
                       : orbitButton == OrbitMouseButton.Right ? mouse.rightButton
                       : mouse.middleButton;
            pos = mouse.position.ReadValue();
            btnDown = button.wasPressedThisFrame;
            btnHeld = button.isPressed;
            delta = mouse.delta.ReadValue();
            scroll = mouse.scroll.ReadValue().y;
#else
            int b = (int)orbitButton;
            pos = Input.mousePosition;
            btnDown = Input.GetMouseButtonDown(b);
            btnHeld = Input.GetMouseButton(b);
            delta = btnDown ? Vector2.zero : pos - _lastMousePos;
            scroll = Input.mouseScrollDelta.y;
#endif
            _lastMousePos = pos;
        }

        /// <summary>Чи знаходиться курсор над інтерактивним елементом UI Toolkit.</summary>
        private bool IsPointerOverUI(Vector2 screenPos)
        {
            if (uiDocument == null) return false;
            var root = uiDocument.rootVisualElement;
            var panel = root?.panel;
            if (panel == null) return false;

            // Екранні координати мають початок знизу зліва, панель — зверху зліва.
            Vector2 panelPos = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screenPos.x, Screen.height - screenPos.y));
            return panel.Pick(panelPos) != null;
        }

        private void ApplyTransform()
        {
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 pos = Pivot + rot * new Vector3(0f, 0f, -_distance);
            Quaternion look = rot;
            // Щойно обрали нову ціль: камера на місці, погляд плавно доводиться на неї.
            if (_aimT < 1f)
            {
                _aimT = Mathf.Min(1f, _aimT + Time.unscaledDeltaTime / focusAimTime);
                look = Quaternion.Slerp(_aimFrom, rot, Mathf.SmoothStep(0f, 1f, _aimT));
            }
            transform.SetPositionAndRotation(pos, look);
        }

        /// <summary>Знімок поточного стану камери (для JSON).</summary>
        public OrbitCameraState CaptureState() => new OrbitCameraState
        {
            yaw = _targetYaw,
            pitch = _targetPitch,
            distance = _targetDistance,
            position = transform.position,
            rotation = transform.rotation
        };

        /// <summary>Відновлює стан камери. За замовчуванням миттєво (Ф-21).</summary>
        public void ApplyState(OrbitCameraState state, bool instant = true)
        {
            _targetYaw = state.yaw;
            _targetPitch = Mathf.Clamp(state.pitch, PitchMin, PitchMax);
            _targetDistance = Mathf.Clamp(state.distance, MinDist, MaxDist);
            _initialized = true;

            if (instant)
            {
                _yaw = _targetYaw;
                _pitch = _targetPitch;
                _distance = _targetDistance;
                ApplyTransform();
            }
        }

        private static float NormalizeAngle(float a)
        {
            a %= 360f;
            return a > 180f ? a - 360f : a;
        }

        private void OnValidate()
        {
            if (maxDistance < minDistance) maxDistance = minDistance;
            if (pitchLimits.y < pitchLimits.x) pitchLimits.y = pitchLimits.x;
        }
    }
}
