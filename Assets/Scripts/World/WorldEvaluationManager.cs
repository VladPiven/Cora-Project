using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Обчислювач і транслятор стану світу.
    /// 1) Приймає вхідні значення (6 осей + Seed) від UI / завантаження.
    /// 2) Через 0,1 с після зміни плавно (≤ ~2 с) переводить поточний стан до цільового (Ф-18).
    /// 3) Кожного разу, коли поточний стан змінюється, рахує змінні світу
    ///    (сирі осі + усі <see cref="WorldVariableEvaluator"/>) і розсилає лише ті, що змінились:
    ///    у <see cref="WorldReactor"/>-и, у подію <see cref="VariablesChanged"/> і, за бажанням, у шейдери.
    /// Сам менеджер нічого в сцені не змінює — об'єкти вирішують за себе.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    [DisallowMultipleComponent]
    public class WorldEvaluationManager : MonoBehaviour
    {
        /// <summary>Поточний менеджер у сцені.</summary>
        public static WorldEvaluationManager Instance { get; private set; }

        [Header("Початковий стан")]
        [SerializeField] private WorldState initialState;

        [Header("Плавні переходи (Ф-18)")]
        [Tooltip("Затримка між відпусканням слайдера і стартом еволюції, с.")]
        [SerializeField, Min(0f)] private float commitDelay = 0.1f;
        [Tooltip("Тривалість переходу для найменшої зміни, с.")]
        [SerializeField, Min(0.01f)] private float minTransitionDuration = 0.25f;
        [Tooltip("Тривалість переходу для максимальної зміни (з -1 до +1), с.")]
        [SerializeField, Min(0.01f)] private float maxTransitionDuration = 2f;

        [Header("Трансляція")]
        [Tooltip("Дублювати змінені змінні у глобальні float шейдерів як _World_<Name>.")]
        [SerializeField] private bool pushShaderGlobals = true;

        private static readonly List<WorldReactor> s_Reactors = new List<WorldReactor>();
        private readonly List<WorldReactor> _reactorBuffer = new List<WorldReactor>();

        private readonly WorldVariables _vars = new WorldVariables();
        private WorldVariableEvaluator[] _evaluators = Array.Empty<WorldVariableEvaluator>();

        private WorldState _pending;   // виставлено користувачем, ще не закомічено
        private WorldState _target;    // закомічений цільовий стан
        private WorldState _current;   // поточний анімований стан
        private WorldState _from;

        private float _commitTimer = -1f;
        private bool _inTransition;
        private float _transitionTime;
        private float _transitionDuration;
        private bool _evaluatedOnce;

        // ---------- Публічне API ----------

        /// <summary>Таблиця обчислених змінних (лише читання).</summary>
        public WorldVariables Variables => _vars;

        /// <summary>Закомічений цільовий стан (те, що показують слайдери).</summary>
        public WorldState TargetState => _target;

        /// <summary>Поточний анімований стан.</summary>
        public WorldState CurrentState => _current;

        /// <summary>Поточний Seed.</summary>
        public int Seed => _target.seed;

        /// <summary>Чи світ зараз змінюється.</summary>
        public bool IsEvolving => _inTransition || _commitTimer >= 0f;

        /// <summary>Значення змінної світу.</summary>
        public float Get(WorldVar v) => _vars.Get(v);

        /// <summary>Після кожного проходу, у якому змінилась хоч одна змінна.</summary>
        public event Action<WorldVariables> VariablesChanged;

        /// <summary>Змінився цільовий стан (коміт слайдера, завантаження, скидання). Для синхронізації UI.</summary>
        public event Action<WorldState> TargetStateChanged;

        /// <summary>Перехід до цільового стану завершено.</summary>
        public event Action<WorldState> TransitionCompleted;

        /// <summary>Змінився Seed.</summary>
        public event Action<int> SeedChanged;

        /// <summary>Підписати реактор. Викликається з <see cref="WorldReactor.OnEnable"/>.</summary>
        public static void RegisterReactor(WorldReactor reactor)
        {
            if (reactor == null || s_Reactors.Contains(reactor)) return;
            s_Reactors.Add(reactor);

            // Об'єкт з'явився після першого обчислення (напр., заспавнений) — одразу даємо йому поточні значення.
            if (Instance != null && Instance._evaluatedOnce) reactor.ForceNotify(Instance._vars);
        }

        /// <summary>Відписати реактор.</summary>
        public static void UnregisterReactor(WorldReactor reactor) => s_Reactors.Remove(reactor);

        /// <summary>Значення осі в цільовому стані.</summary>
        public float GetAxis(WorldAxis axis) => _target[axis];

        /// <summary>
        /// Задати нове значення осі. Еволюція стартує через commitDelay;
        /// повторні виклики за цей час перезапускають таймер.
        /// </summary>
        public void SetAxis(WorldAxis axis, float value)
        {
            value = Mathf.Clamp(value, -1f, 1f);
            if (Mathf.Approximately(_pending[axis], value)) return;
            _pending[axis] = value;
            _commitTimer = commitDelay;
        }

        /// <summary>Встановити Seed (миттєво).</summary>
        public void SetSeed(int seed)
        {
            seed = Mathf.Clamp(seed, WorldState.MinSeed, WorldState.MaxSeed);
            if (seed == _target.seed) return;

            _pending.seed = _target.seed = _current.seed = _from.seed = seed;
            SeedChanged?.Invoke(seed);
            Evaluate();
        }

        /// <summary>Застосувати повний стан (завантаження, скидання).</summary>
        /// <param name="instant">true — без анімації.</param>
        public void ApplyState(WorldState state, bool instant)
        {
            state = state.Clamped();
            bool seedChanged = state.seed != _target.seed;

            _commitTimer = -1f;
            _pending = state;

            if (instant)
            {
                _target = _current = _from = state;
                _inTransition = false;
                if (seedChanged) SeedChanged?.Invoke(state.seed);
                TargetStateChanged?.Invoke(_target);
                Evaluate();
                TransitionCompleted?.Invoke(_current);
                return;
            }

            if (seedChanged)
            {
                _current.seed = state.seed;
                SeedChanged?.Invoke(state.seed);
            }
            CommitPending();
        }

        /// <summary>Плавно повернути світ у нейтральний стан (0 на всіх осях, Seed 0).</summary>
        public void ResetToNeutral() => ApplyState(WorldState.Neutral, instant: false);

        /// <summary>Плавно повернути всі осі в 0 (включно з Size → 40 м), Seed не змінюється.</summary>
        public void ResetAxes()
        {
            var neutral = WorldState.Neutral;
            neutral.seed = _target.seed;
            ApplyState(neutral, instant: false);
        }

        /// <summary>Перерахувати змінні вручну (напр., після вмикання нового evaluator-а).</summary>
        public void ForceReevaluate() => Evaluate();

        // ---------- Unity ----------

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning($"[Cora] Другий {nameof(WorldEvaluationManager)} на '{name}' вимкнено.", this);
                enabled = false;
                return;
            }

            Instance = this;
            _pending = _target = _current = _from = initialState.Clamped();
            _evaluators = GetComponentsInChildren<WorldVariableEvaluator>(includeInactive: true);
        }

        private void Start()
        {
            // Перше обчислення — коли всі об'єкти сцени вже пройшли Awake/OnEnable і підписались.
            Evaluate();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;

            if (_commitTimer >= 0f)
            {
                _commitTimer -= dt;
                if (_commitTimer < 0f) CommitPending();
            }

            if (!_inTransition) return;

            _transitionTime += dt;
            float t = Mathf.Clamp01(_transitionTime / _transitionDuration);
            float eased = t * t * (3f - 2f * t);
            _current = WorldState.Lerp(_from, _target, eased);

            if (t >= 1f)
            {
                _inTransition = false;
                _current = _target;
            }

            Evaluate();
            if (!_inTransition) TransitionCompleted?.Invoke(_current);
        }

        // ---------- Внутрішнє ----------

        private void CommitPending()
        {
            _commitTimer = -1f;
            _target = _pending;
            TargetStateChanged?.Invoke(_target);

            float delta = _current.MaxAxisDelta(_target);
            if (delta < 1e-4f)
            {
                _current = _target;
                _inTransition = false;
                Evaluate();
                return;
            }

            _from = _current;
            _transitionTime = 0f;
            _transitionDuration = Mathf.Lerp(minTransitionDuration, maxTransitionDuration, delta / 2f);
            _inTransition = true;
        }

        private void Evaluate()
        {
            _vars.BeginPass();

            // 1. Сирі вхідні значення.
            for (int i = 0; i < WorldState.AxisCount; i++)
            {
                var axis = (WorldAxis)i;
                _vars.Set(WorldVars.ForAxis(axis), _current[axis]);
            }
            _vars.Set(WorldVars.Seed, _current.seed);
            _vars.Set(WorldVars.ArenaSize, ArenaScale.SizeFromAxis(_current.size));

            // 2. Похідні змінні.
            foreach (var evaluator in _evaluators)
            {
                if (evaluator != null && evaluator.isActiveAndEnabled)
                    evaluator.Evaluate(_current, _vars);
            }

            _evaluatedOnce = true;
            if (_vars.ChangedCount == 0) return;

            // 3. Трансляція.
            if (pushShaderGlobals) _vars.PushChangedToShaders();

            VariablesChanged?.Invoke(_vars);

            _reactorBuffer.Clear();
            _reactorBuffer.AddRange(s_Reactors); // реактор може відписатись у колбеку
            foreach (var reactor in _reactorBuffer)
            {
                if (reactor != null) reactor.NotifyIfInterested(_vars);
            }
        }
    }
}
