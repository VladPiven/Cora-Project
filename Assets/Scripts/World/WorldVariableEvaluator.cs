using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Модуль обчислення змінних світу. Додавай нащадків як компоненти на об'єкт з
    /// <see cref="WorldEvaluationManager"/> (або його дочірні об'єкти).
    /// Менеджер викликає їх по черзі (порядок компонентів), тож пізніший модуль
    /// може читати змінні, вже пораховані попереднім.
    /// </summary>
    public abstract class WorldVariableEvaluator : MonoBehaviour
    {
        /// <summary>
        /// Порахувати змінні з поточного (анімованого) стану і записати через <c>vars.Set(...)</c>.
        /// Викликається лише тоді, коли стан змінився.
        /// </summary>
        public abstract void Evaluate(in WorldState state, WorldVariables vars);
    }
}
