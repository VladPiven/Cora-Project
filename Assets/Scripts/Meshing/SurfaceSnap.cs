using Cora.Shape;
using Cora.World;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Cora.Meshing
{
    /// <summary>
    /// Тримає об'єкт на поверхні діорами (для Key Object). Після кожної перебудови мешу шукає поверхню
    /// у своїй точці XZ і плавно переїжджає туди. Коли печера закрита — ставить об'єкт на дно зали.
    /// </summary>
    public class SurfaceSnap : MonoBehaviour
    {
        [SerializeField] private DioramaMeshReactor diorama;
        [Tooltip("Відстань від поверхні до pivot об'єкта (для куба 1×1×1 з pivot у центрі — 0.5).")]
        [SerializeField] private float heightOffset = 0.5f;
        [SerializeField, Min(0.1f)] private float followSharpness = 8f;
        [Tooltip("Коли поверхня над печерою розчинена — ставити об'єкт на дно зали.")]
        [SerializeField] private bool preferCaveFloor = true;

        private float _targetY;
        private bool _hasTarget;
        private bool _suspended;
        private Vector2 _homeXZ;

        /// <summary>Висота, на яку об'єкт стає у своїй («домашній») точці XZ.</summary>
        public float TargetY => _targetY;
        public bool HasTarget => _hasTarget;

        /// <summary>
        /// Призупинити прилипання (камера перенесла об'єкт у вибрану точку фокусу). Поверхня й далі
        /// рахується — для домашньої точки XZ, щоб повернутися туди на правильну висоту.
        /// </summary>
        public void Suspend()
        {
            if (_suspended) return;
            _suspended = true;
            _homeXZ = new Vector2(transform.position.x, transform.position.z);
        }

        /// <summary>Знову тримати об'єкт на поверхні в його поточній точці XZ.</summary>
        public void Resume() => _suspended = false;

        private static readonly ProfilerMarker s_RecalculateMarker = new ProfilerMarker("Cora.SurfaceSnap.Recalculate");

        private void OnEnable()
        {
            if (diorama == null) diorama = DioramaMeshReactor.Instance;
            if (diorama == null) diorama = FindAnyObjectByType<DioramaMeshReactor>();
            if (diorama == null) return;

            diorama.MeshRebuilt += Recalculate;
            if (diorama.HasMesh) Recalculate();
        }

        private void OnDisable()
        {
            if (diorama != null) diorama.MeshRebuilt -= Recalculate;
        }

        private void Recalculate()
        {
            using var marker = s_RecalculateMarker.Auto();
            WorldShape shape = diorama.CurrentShape;   // одна копія — далі методи викликаються на локальній змінній
            GridInfo grid = diorama.CurrentGrid;
            Vector3 pos = transform.position;
            float2 xz = _suspended ? new float2(_homeXZ.x, _homeXZ.y) : new float2(pos.x, pos.z);

            float start = shape.topY;
            var world = WorldEvaluationManager.Instance;
            bool caveClosed = world != null && world.Get(ShapeVars.CaveClosed) > 0.5f;
            if (preferCaveFloor && caveClosed && shape.hallStrength > 0.3f)
                start = shape.hallCenter.y + shape.hallRadii.y * 0.4f;

            if (shape.FindSurfaceY(xz, start, shape.baseY, grid.cell * 0.5f, out float y))
            {
                _targetY = y + heightOffset;
                if (!_hasTarget && !_suspended)
                {
                    pos.y = _targetY;
                    transform.position = pos;
                }
                _hasTarget = true;
            }
        }

        private void Update()
        {
            if (!_hasTarget || _suspended) return;
            Vector3 pos = transform.position;
            float k = 1f - Mathf.Exp(-followSharpness * Time.unscaledDeltaTime);
            pos.y = Mathf.Lerp(pos.y, _targetY, k);
            transform.position = pos;
        }
    }
}
