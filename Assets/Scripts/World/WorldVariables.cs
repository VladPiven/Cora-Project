using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Ідентифікатор змінної світу (аналог Shader.PropertyToID).
    /// Створюй один раз і зберігай у static readonly полі:
    /// <code>public static readonly WorldVar WaterLevel = WorldVar.Get("WaterLevel");</code>
    /// </summary>
    public readonly struct WorldVar : IEquatable<WorldVar>
    {
        private readonly int _id; // 0 — невалідна змінна, індекс = _id - 1

        internal WorldVar(int index) => _id = index + 1;

        /// <summary>Чи змінна створена через <see cref="Get"/>.</summary>
        public bool IsValid => _id > 0;

        internal int Index => _id - 1;

        /// <summary>Ім'я змінної.</summary>
        public string Name => IsValid ? Registry.Names[Index] : "<invalid>";

        /// <summary>Ідентифікатор глобальної властивості шейдера: "_World_" + Name.</summary>
        public int ShaderId => IsValid ? Registry.ShaderIds[Index] : 0;

        /// <summary>Повертає (або реєструє) змінну з цим іменем.</summary>
        public static WorldVar Get(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("Ім'я змінної порожнє.", nameof(name));
            if (!Registry.Lookup.TryGetValue(name, out int index))
            {
                index = Registry.Names.Count;
                Registry.Names.Add(name);
                Registry.ShaderIds.Add(Shader.PropertyToID("_World_" + name));
                Registry.Lookup.Add(name, index);
            }
            return new WorldVar(index);
        }

        /// <summary>Кількість зареєстрованих змінних.</summary>
        public static int Count => Registry.Names.Count;

        public bool Equals(WorldVar other) => _id == other._id;
        public override bool Equals(object obj) => obj is WorldVar v && Equals(v);
        public override int GetHashCode() => _id;
        public override string ToString() => Name;

        private static class Registry
        {
            public static readonly Dictionary<string, int> Lookup = new Dictionary<string, int>();
            public static readonly List<string> Names = new List<string>();
            public static readonly List<int> ShaderIds = new List<int>();
        }
    }

    /// <summary>
    /// Таблиця обчислених змінних світу ("blackboard").
    /// Пишуть у неї лише <see cref="WorldEvaluationManager"/> та <see cref="WorldVariableEvaluator"/>;
    /// усі інші об'єкти тільки читають.
    /// </summary>
    public sealed class WorldVariables
    {
        private const float Epsilon = 1e-5f;

        private float[] _values = new float[32];
        private bool[] _defined = new bool[32];
        private int[] _changedPass = new int[32];
        private readonly List<int> _changedThisPass = new List<int>(32);
        private int _pass;

        /// <summary>Номер поточного проходу обчислення.</summary>
        public int Pass => _pass;

        /// <summary>Кількість змінних, які змінились у поточному проході.</summary>
        public int ChangedCount => _changedThisPass.Count;

        /// <summary>Значення змінної (0, якщо ще не обчислена).</summary>
        public float Get(WorldVar v)
        {
            int i = v.Index;
            return v.IsValid && i < _values.Length ? _values[i] : 0f;
        }

        /// <summary>Те саме, що <see cref="Get"/>.</summary>
        public float this[WorldVar v] => Get(v);

        /// <summary>Чи змінна вже має значення.</summary>
        public bool IsDefined(WorldVar v) => v.IsValid && v.Index < _defined.Length && _defined[v.Index];

        /// <summary>Чи змінилась змінна в поточному проході.</summary>
        public bool HasChanged(WorldVar v) =>
            v.IsValid && v.Index < _changedPass.Length && _defined[v.Index] && _changedPass[v.Index] == _pass;

        /// <summary>Чи змінилась хоч одна зі змінних у поточному проході.</summary>
        public bool AnyChanged(WorldVar[] vars)
        {
            if (vars == null || vars.Length == 0) return ChangedCount > 0;
            for (int i = 0; i < vars.Length; i++)
                if (HasChanged(vars[i])) return true;
            return false;
        }

        /// <summary>
        /// Записує значення. Повертає true, якщо воно реально змінилось.
        /// Викликай лише з <see cref="WorldVariableEvaluator.Evaluate"/>.
        /// </summary>
        public bool Set(WorldVar v, float value)
        {
            if (!v.IsValid) return false;
            int i = v.Index;
            EnsureCapacity(i + 1);

            if (_defined[i] && Mathf.Abs(_values[i] - value) <= Epsilon) return false;

            _values[i] = value;
            _defined[i] = true;
            if (_changedPass[i] != _pass)
            {
                _changedPass[i] = _pass;
                _changedThisPass.Add(i);
            }
            return true;
        }

        /// <summary>Перелік змінних, змінених у поточному проході.</summary>
        public IEnumerable<WorldVar> ChangedVariables()
        {
            foreach (int i in _changedThisPass) yield return new WorldVar(i);
        }

        internal void BeginPass()
        {
            _pass++;
            _changedThisPass.Clear();
        }

        internal void PushChangedToShaders()
        {
            foreach (int i in _changedThisPass)
                Shader.SetGlobalFloat(new WorldVar(i).ShaderId, _values[i]);
        }

        private void EnsureCapacity(int size)
        {
            if (size <= _values.Length) return;
            int n = Mathf.Max(size, _values.Length * 2);
            Array.Resize(ref _values, n);
            Array.Resize(ref _defined, n);
            Array.Resize(ref _changedPass, n);
        }
    }

    /// <summary>
    /// Каталог змінних світу. Сирі осі публікує сам менеджер;
    /// сюди ж додавай нові похідні змінні, коли вирішиш, які потрібні.
    /// </summary>
    public static class WorldVars
    {
        // --- Вхідні значення (публікує WorldEvaluationManager) ---
        /// <summary>Сире значення осі Size [-1; +1].</summary>
        public static readonly WorldVar Size = WorldVar.Get("Size");
        /// <summary>Сторона арени в метрах (8…120), плавно анімується під час переходу.</summary>
        public static readonly WorldVar ArenaSize = WorldVar.Get("ArenaSize");
        public static readonly WorldVar Climate = WorldVar.Get("Climate");
        public static readonly WorldVar Verticality = WorldVar.Get("Verticality");
        public static readonly WorldVar Terrain = WorldVar.Get("Terrain");
        public static readonly WorldVar Humidity = WorldVar.Get("Humidity");
        public static readonly WorldVar SeaLevel = WorldVar.Get("SeaLevel");
        public static readonly WorldVar Nature = WorldVar.Get("Nature");
        public static readonly WorldVar Population = WorldVar.Get("Population");
        /// <summary>Anomaly — вигляд поверхні (ClimateVars.Surf*) і шар плану AnomalyLayer; Weather — погода (WeatherDirector → _Wx_* у шейдерах).</summary>
        public static readonly WorldVar Anomaly = WorldVar.Get("Anomaly");
        public static readonly WorldVar Weather = WorldVar.Get("Weather");
        public static readonly WorldVar Seed = WorldVar.Get("Seed");

        // --- Похідні (рахують WorldVariableEvaluator-и). Приклади: ---
        // public static readonly WorldVar WaterLevel = WorldVar.Get("WaterLevel");
        // public static readonly WorldVar SnowAmount = WorldVar.Get("SnowAmount");

        /// <summary>Змінна, що відповідає осі.</summary>
        public static WorldVar ForAxis(WorldAxis axis)
        {
            switch (axis)
            {
                case WorldAxis.Size: return Size;
                case WorldAxis.Climate: return Climate;
                case WorldAxis.Verticality: return Verticality;
                case WorldAxis.Terrain: return Terrain;
                case WorldAxis.Humidity: return Humidity;
                case WorldAxis.SeaLevel: return SeaLevel;
                case WorldAxis.Nature: return Nature;
                case WorldAxis.Population: return Population;
                case WorldAxis.Anomaly: return Anomaly;
                case WorldAxis.Weather: return Weather;
                default: throw new ArgumentOutOfRangeException(nameof(axis), axis, null);
            }
        }
    }
}
