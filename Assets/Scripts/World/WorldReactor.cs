using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Базовий клас для об'єктів, що реагують на змінні світу.
    /// Об'єкт сам вирішує, які змінні йому потрібні (<see cref="WatchedVariables"/>),
    /// і отримує <see cref="OnWorldChanged"/> лише коли змінилась хоч одна з них.
    /// Одразу після появи в сцені отримує виклик з поточними значеннями.
    /// </summary>
    public abstract class WorldReactor : MonoBehaviour
    {
        private WorldVar[] _watched;

        /// <summary>
        /// Змінні, за якими стежить об'єкт. Порожній масив або null — реагувати на будь-яку зміну.
        /// Читається один раз у OnEnable.
        /// </summary>
        protected abstract WorldVar[] WatchedVariables { get; }

        /// <summary>Викликається, коли змінилась хоч одна зі змінних, за якими стежить об'єкт.</summary>
        protected abstract void OnWorldChanged(WorldVariables vars);

        protected virtual void OnEnable()
        {
            _watched = WatchedVariables;
            WorldEvaluationManager.RegisterReactor(this);
        }

        protected virtual void OnDisable()
        {
            WorldEvaluationManager.UnregisterReactor(this);
        }

        internal void NotifyIfInterested(WorldVariables vars)
        {
            if (vars.AnyChanged(_watched)) OnWorldChanged(vars);
        }

        internal void ForceNotify(WorldVariables vars) => OnWorldChanged(vars);
    }
}
