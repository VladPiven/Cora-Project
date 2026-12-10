using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Props
{
    /// <summary>
    /// Малює тисячі екземплярів природи через GPU instancing (без GameObject на кожну травинку).
    /// Арена ділиться на чанки; для кожного чанка й моделі LOD обирається за висотою на екрані
    /// (як у LOD Group). Якщо рівня немає — сусідній займає його діапазон.
    /// Розкладка матриць — у Burst-джобі, у сталі NativeList (без сміття й без C#-циклу на кожен екземпляр);
    /// малювання — прямо з NativeArray.
    /// Плавна поява (Ф-33): новий набір порівнюється з попереднім; те саме (або ледь зсунуте) стоїть / переїжджає,
    /// нове виростає, зникле зменшується (масштаб у матриці). Трава й дрібний покрив — без анімації.
    /// </summary>
    public sealed class PropInstanceRenderer
    {
        /// <summary>Пороги LOD (частка висоти екрана): LOD0 ≥ x, LOD1 ≥ y, LOD2 ≥ z, інакше сховано.</summary>
        public Vector3 thresholds = new Vector3(0.3f, 0.1f, 0.006f);
        /// <summary>Поріг зникнення для дрібного покриву (трава, квіти).</summary>
        public float coverCull = 0.004f;
        public bool castShadows = true;
        /// <summary>Тіні від трави й дрібного покриву (дорого: їх найбільше, а тінь майже не видно).</summary>
        public bool coverShadows = false;
        public int layer;

        [System.NonSerialized] public bool animate = true;
        [System.NonSerialized] public float appearTime = 0.55f;
        [System.NonSerialized] public float vanishTime = 0.35f;
        /// <summary>Найбільше екземплярів, що анімуються одночасно (решта — одразу).</summary>
        [System.NonSerialized] public int animBudget = 8000;
        /// <summary>Наскільки далеко екземпляр може зсунутись і лишитись тим самим (м).</summary>
        [System.NonSerialized] public float matchDistance = 0.7f;
        [System.NonSerialized] public float moveTime = 0.35f;

        private const int MaxPerCall = 1023;
        internal const int MaxParts = 8;

        private sealed class PropInfo
        {
            public bool valid;
            public bool cover;
            public int lodCount;
            public Material material;
            public MaterialPropertyBlock mpb;
            public Mesh[] meshes;
            public int[] lods;
        }

        internal struct Anim
        {
            public int batch, index;
            public float3 pos;
            public quaternion rot;    // уже з поворотом каталогу
            public float3 scale;
            public float start;
            public byte grow;
            public byte move;
            public float3 from;
            public ulong key;
        }

        // ---- моделі (кеш на каталог)
        private PropCatalog _catalog;
        private int _catalogCount = -1;
        private PropInfo[] _props = new PropInfo[0];
        private NativeArray<float4x4> _propLocal;   // [prop * MaxParts + part]
        private NativeArray<int> _propParts;
        private NativeArray<byte> _propCover;
        private NativeArray<float2> _propSize;      // висота, горизонтальний радіус

        // ---- розкладка (сталі буфери)
        private NativeList<float4x4> _partM;
        private NativeList<int> _batchStart, _batchCount, _batchPartBase;
        private NativeList<float> _batchHeight;
        private NativeList<float3> _chunkMin, _chunkMax;
        private NativeList<int> _batchOf, _localIdx;
        private readonly List<int> _active = new List<int>();
        private float2 _origin;
        private float _chunkSize;
        private int _chunkRes;
        private int _numProps;

        // ---- анімація
        // Анімації — у NativeList: щокадровий крок (AnimTickJob) іде в Burst, а не керованим циклом по ~8 тис. записів.
        private NativeList<Anim> _anims;
        private NativeList<ulong> _doneGrow;
        private readonly Dictionary<ulong, float> _growStart = new Dictionary<ulong, float>();
        private NativeList<ulong> _prevKeys;
        private NativeList<PropInstance> _prevInst;
        private float _now;

        public int InstanceCount { get; private set; }
        public int AnimatingCount => _anims.IsCreated ? _anims.Length : 0;

        public PropInstanceRenderer()
        {
            _prevKeys = new NativeList<ulong>(1024, Allocator.Persistent);
            _prevInst = new NativeList<PropInstance>(1024, Allocator.Persistent);
            _partM = new NativeList<float4x4>(4096, Allocator.Persistent);
            _batchStart = new NativeList<int>(256, Allocator.Persistent);
            _batchCount = new NativeList<int>(256, Allocator.Persistent);
            _batchPartBase = new NativeList<int>(256, Allocator.Persistent);
            _batchHeight = new NativeList<float>(256, Allocator.Persistent);
            _chunkMin = new NativeList<float3>(36, Allocator.Persistent);
            _chunkMax = new NativeList<float3>(36, Allocator.Persistent);
            _batchOf = new NativeList<int>(4096, Allocator.Persistent);
            _localIdx = new NativeList<int>(4096, Allocator.Persistent);
            _anims = new NativeList<Anim>(1024, Allocator.Persistent);
            _doneGrow = new NativeList<ulong>(256, Allocator.Persistent);
        }

        public void Dispose()
        {
            if (_prevKeys.IsCreated) _prevKeys.Dispose();
            if (_prevInst.IsCreated) _prevInst.Dispose();
            if (_partM.IsCreated) _partM.Dispose();
            if (_batchStart.IsCreated) _batchStart.Dispose();
            if (_batchCount.IsCreated) _batchCount.Dispose();
            if (_batchPartBase.IsCreated) _batchPartBase.Dispose();
            if (_batchHeight.IsCreated) _batchHeight.Dispose();
            if (_chunkMin.IsCreated) _chunkMin.Dispose();
            if (_chunkMax.IsCreated) _chunkMax.Dispose();
            if (_batchOf.IsCreated) _batchOf.Dispose();
            if (_localIdx.IsCreated) _localIdx.Dispose();
            if (_anims.IsCreated) _anims.Dispose();
            if (_doneGrow.IsCreated) _doneGrow.Dispose();
            DisposePropArrays();
        }

        private void DisposePropArrays()
        {
            if (_propLocal.IsCreated) _propLocal.Dispose();
            if (_propParts.IsCreated) _propParts.Dispose();
            if (_propCover.IsCreated) _propCover.Dispose();
            if (_propSize.IsCreated) _propSize.Dispose();
        }

        /// <summary>Кеш моделей каталогу: меші LOD, локальні матриці, матеріал, блок властивостей (один на модель).</summary>
        private void EnsureProps(PropCatalog catalog)
        {
            if (ReferenceEquals(catalog, _catalog) && catalog.entries.Count == _catalogCount && _propLocal.IsCreated) return;
            _catalog = catalog;
            _catalogCount = catalog.entries.Count;
            int n = _catalogCount;
            _numProps = n;
            DisposePropArrays();
            _propLocal = new NativeArray<float4x4>(Mathf.Max(1, n * MaxParts), Allocator.Persistent);
            _propParts = new NativeArray<int>(Mathf.Max(1, n), Allocator.Persistent);
            _propCover = new NativeArray<byte>(Mathf.Max(1, n), Allocator.Persistent);
            _propSize = new NativeArray<float2>(Mathf.Max(1, n), Allocator.Persistent);
            _props = new PropInfo[n];
            for (int i = 0; i < n; i++)
            {
                var info = new PropInfo();
                _props[i] = info;
                PropEntry entry = catalog.entries[i];
                if (entry == null || entry.parts.Count == 0) continue;
                var traits = PropDefaults.Get(entry.id);
                var meshes = new List<Mesh>();
                var lods = new List<int>();
                bool vertexColors = false;
                foreach (var p in entry.parts)
                {
                    if (p.mesh == null || p.spin || meshes.Count >= MaxParts) continue;
                    _propLocal[i * MaxParts + meshes.Count] = (float4x4)p.local;
                    meshes.Add(p.mesh);
                    lods.Add(p.lod);
                    vertexColors |= p.hasVertexColors;
                }
                if (meshes.Count == 0) continue;
                info.valid = true;
                info.cover = traits.tone == ToneGroup.Grass || entry.Height < 0.7f;
                info.lodCount = Mathf.Max(1, entry.lodCount);
                info.material = catalog.MaterialFor(entry);
                info.mpb = new MaterialPropertyBlock();
                info.meshes = meshes.ToArray();
                info.lods = lods.ToArray();
                PropMaterialProps.Fill(info.mpb, entry, traits, vertexColors);
                if (info.material != null && !info.material.enableInstancing) info.material.enableInstancing = true;
                _propParts[i] = meshes.Count;
                _propCover[i] = (byte)(info.cover ? 1 : 0);
                _propSize[i] = new float2(entry.Height, entry.HorizontalRadius);
            }
        }

        /// <summary>Замінити набір екземплярів.</summary>
        public void SetInstances(PropCatalog catalog, NativeArray<PropInstance> instances, List<PropInstance> extra, float arenaSize)
        {
            InstanceCount = 0;
            _active.Clear();
            if (catalog == null) { _anims.Clear(); _prevKeys.Clear(); _prevInst.Clear(); return; }
            _now = Time.unscaledTime;
            using (Cora.Meshing.CoraTiming.Measure("Props.Nature.EnsureProps")) EnsureProps(catalog);

            float half = arenaSize * 0.5f;
            _chunkRes = Mathf.Clamp(Mathf.CeilToInt(arenaSize / 24f), 1, 6);
            _chunkSize = arenaSize / _chunkRes;
            _origin = new float2(-half, -half);

            // ---- порівняння з попереднім набором (Burst) ----
            int nInst = instances.IsCreated ? instances.Length : 0;
            int nExtra = extra != null ? extra.Count : 0;
            int total = nInst + nExtra;
            var all = new NativeArray<PropInstance>(total, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            if (nInst > 0) NativeArray<PropInstance>.Copy(instances, 0, all, 0, nInst);
            for (int i = 0; i < nExtra; i++) all[nInst + i] = extra[i];
            var keys = new NativeArray<ulong>(total, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var kept = new NativeArray<byte>(total, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var match = new NativeArray<int>(total, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var gone = new NativeArray<byte>(_prevInst.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var keptCount = new NativeReference<int>(Allocator.TempJob);
            using (Cora.Meshing.CoraTiming.Measure("Props.Nature.Diff"))
                InstanceDiff.Run(all, _prevInst.AsArray(), keys, kept, match, gone, keptCount, matchDistance, arenaSize);

            int prevN = _prevInst.Length;
            bool anim = animate && prevN > 0 && keptCount.Value >= 0.3f * Mathf.Min(prevN, total);

            // Що малюємо: новий набір + зникле, що ще зменшується (не покрив, у межах бюджету).
            var goneList = new List<int>();
            int budget = animBudget;
            if (anim)
                for (int i = 0; i < prevN && goneList.Count < budget; i++)
                {
                    if (gone[i] == 0) continue;
                    int pr = _prevInst[i].prop;
                    if (pr < 0 || pr >= _numProps || _propCover[pr] != 0 || _propParts[pr] == 0) continue;
                    goneList.Add(i);
                }
            int drawN = total + goneList.Count;
            var draw = new NativeArray<PropInstance>(drawN, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            if (total > 0) NativeArray<PropInstance>.Copy(all, 0, draw, 0, total);
            for (int g = 0; g < goneList.Count; g++) draw[total + g] = _prevInst[goneList[g]];

            // ---- розкладка по чанках × моделях, матриці частин (Burst) ----
            quaternion fwd = quaternion.Euler(0f, math.radians(catalog.forwardYaw), 0f);
            using (Cora.Meshing.CoraTiming.Measure("Props.Nature.Layout"))
            {
                new InstanceLayoutJob
                {
                    Draw = draw,
                    PropLocal = _propLocal, PropParts = _propParts, PropSize = _propSize,
                    NumProps = _numProps, ChunkRes = _chunkRes, ChunkSize = _chunkSize, Origin = _origin, Fwd = fwd,
                    PartM = _partM, BatchStart = _batchStart, BatchCount = _batchCount, BatchPartBase = _batchPartBase,
                    BatchHeight = _batchHeight, ChunkMin = _chunkMin, ChunkMax = _chunkMax,
                    BatchOf = _batchOf, LocalIdx = _localIdx,
                }.Run();
                // Матриці частин — паралельно (кожен екземпляр пише лише свої клітинки PartM).
                new InstanceMatricesJob
                {
                    Draw = draw, PropLocal = _propLocal, PropParts = _propParts, Fwd = fwd,
                    BatchOf = _batchOf.AsArray(), LocalIdx = _localIdx.AsArray(),
                    BatchCount = _batchCount.AsArray(), BatchPartBase = _batchPartBase.AsArray(), PartM = _partM.AsArray(),
                }.Schedule(drawN, 256).Complete();
            }

            for (int b = 0; b < _batchCount.Length; b++)
            {
                if (_batchCount[b] == 0) continue;
                var info = _props[b % _numProps];
                if (info == null || !info.valid || info.material == null) continue;
                _active.Add(b);
                InstanceCount += _batchCount[b];
            }

            // ---- анімації ----
            var tAnim = Cora.Meshing.CoraTiming.Measure("Props.Nature.Anims");
            var oldGrow = anim ? new Dictionary<ulong, float>(_growStart) : new Dictionary<ulong, float>();
            _anims.Clear();
            _growStart.Clear();
            if (anim)
            {
                var growSet = new NativeParallelHashSet<ulong>(math.max(oldGrow.Count, 1), Allocator.TempJob);
                foreach (var kv in oldGrow) growSet.Add(kv.Key);
                var cands = new NativeList<int>(1024, Allocator.TempJob);
                new AnimCandidatesJob
                {
                    Draw = draw, BatchOf = _batchOf.AsArray(), PropCover = _propCover, Kept = kept, Match = match,
                    PrevKeys = _prevKeys.AsArray(), PrevInst = _prevInst.AsArray(), Growing = growSet, Total = total, Out = cands,
                }.Run();
                for (int ci = 0; ci < cands.Length && budget > 0; ci++)
                {
                    int i = cands[ci];
                    int b = _batchOf[i];
                    ulong key = keys[i];
                    PropInstance inst = draw[i];
                    if (kept[i] != 0)
                    {
                        int j = match[i];
                        if (oldGrow.TryGetValue(_prevKeys[j], out float st0))
                        {
                            AddAnim(b, _localIdx[i], inst, fwd, st0, 1, 0, default, key);
                            _growStart[key] = st0;
                            budget--;
                            continue;
                        }
                        float3 from = _prevInst[j].position;
                        if (math.lengthsq(from - inst.position) < 0.0004f) continue;   // стоїть
                        AddAnim(b, _localIdx[i], inst, fwd, _now, 0, 1, from, key);
                        budget--;
                        continue;
                    }
                    float st = _now + Delay(key);
                    AddAnim(b, _localIdx[i], inst, fwd, st, 1, 0, default, key);
                    _growStart[key] = st;
                    budget--;
                }
                cands.Dispose();
                growSet.Dispose();
                for (int g = 0; g < goneList.Count; g++)
                {
                    int i = total + g;
                    int b = _batchOf[i];
                    if (b < 0) continue;
                    AddAnim(b, _localIdx[i], draw[i], fwd, _now, 0, 0, default, 0);
                }
            }

            tAnim.Dispose();
            // ---- запам'ятати новий набір ----
            _prevKeys.ResizeUninitialized(total);
            _prevInst.ResizeUninitialized(total);
            if (total > 0)
            {
                NativeArray<ulong>.Copy(keys, _prevKeys.AsArray(), total);
                NativeArray<PropInstance>.Copy(all, _prevInst.AsArray(), total);
            }
            all.Dispose(); keys.Dispose(); kept.Dispose(); match.Dispose(); gone.Dispose(); keptCount.Dispose(); draw.Dispose();
            using (Cora.Meshing.CoraTiming.Measure("Props.Nature.Tick")) Tick(_now);
        }

        private void AddAnim(int b, int k, in PropInstance inst, quaternion fwd, float start, byte grow, byte move, float3 from, ulong key)
        {
            float w = inst.width > 0f ? inst.width : 1f;
            _anims.Add(new Anim
            {
                batch = b, index = k, pos = inst.position, rot = math.mul(inst.rotation, fwd),
                scale = new float3(inst.scale * w, inst.scale, inst.scale * w),
                start = start, grow = grow, move = move, from = from, key = key,
            });
        }

        private static float Delay(ulong key)
        {
            uint h = (uint)(key ^ (key >> 29) ^ (key >> 47)) * 0x9E3779B1u;
            return (h >> 8) / 16777216f * 0.25f;
        }

        /// <summary>Анімація появи / зникнення / переїзду (викликати щокадру перед <see cref="Draw"/>). Burst.</summary>
        public void Tick(float now)
        {
            _now = now;
            if (!_anims.IsCreated || _anims.Length == 0 || _numProps == 0) return;
            _doneGrow.Clear();
            new AnimTickJob
            {
                Anims = _anims, DoneGrow = _doneGrow, PartM = _partM.AsArray(),
                PropLocal = _propLocal, PropParts = _propParts, BatchCount = _batchCount.AsArray(), BatchPartBase = _batchPartBase.AsArray(),
                NumProps = _numProps, Now = now,
                MoveTime = Mathf.Max(moveTime, 0.01f), AppearTime = Mathf.Max(appearTime, 0.01f), VanishTime = Mathf.Max(vanishTime, 0.01f),
            }.Run();
            for (int i = 0; i < _doneGrow.Length; i++) _growStart.Remove(_doneGrow[i]);
        }

        /// <summary>Малює все для камери (викликати щокадру).</summary>
        public void Draw(Camera cam)
        {
            if (cam == null || _active.Count == 0) return;
            Vector3 camPos = cam.transform.position;
            float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var mats = _partM.AsArray().Reinterpret<Matrix4x4>();

            foreach (int b in _active)
            {
                int chunk = b / _numProps, prop = b % _numProps;
                var info = _props[prop];
                var bounds = new Bounds();
                bounds.SetMinMax(_chunkMin[chunk], _chunkMax[chunk]);
                float dist = Mathf.Max(Mathf.Sqrt(bounds.SqrDistance(camPos)), 0.5f);
                float screenPerMeter = cam.orthographic
                    ? 1f / Mathf.Max(cam.orthographicSize * 2f, 0.01f)
                    : 1f / (2f * dist * tanHalf);
                int lod = PickLod(_batchHeight[b] * screenPerMeter, info.lodCount, info.cover);
                if (lod < 0) continue;

                var rp = new RenderParams(info.material)
                {
                    worldBounds = bounds,
                    shadowCastingMode = castShadows && (!info.cover || coverShadows) ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true,
                    matProps = info.mpb,
                    layer = layer,
                };
                int cnt = _batchCount[b], basei = _batchPartBase[b];
                for (int p = 0; p < info.meshes.Length; p++)
                {
                    if (info.lods[p] != lod) continue;
                    int s0 = basei + p * cnt;
                    for (int st = 0; st < cnt; st += MaxPerCall)
                        Graphics.RenderMeshInstanced(rp, info.meshes[p], 0, mats, Mathf.Min(MaxPerCall, cnt - st), s0 + st);
                }
            }
        }

        /// <summary>LOD за висотою на екрані; відсутній рівень заміщає сусідній.</summary>
        private int PickLod(float screenH, int lodCount, bool cover)
        {
            float cull = cover ? coverCull : thresholds.z;
            if (screenH < cull) return -1;
            int want = screenH >= thresholds.x ? 0 : screenH >= thresholds.y ? 1 : 2;
            return Mathf.Min(want, lodCount - 1);
        }

        public void Clear()
        {
            _active.Clear();
            if (_anims.IsCreated) _anims.Clear();
            _growStart.Clear();
            if (_prevKeys.IsCreated) _prevKeys.Clear();
            if (_prevInst.IsCreated) _prevInst.Clear();
            _catalog = null;
            _catalogCount = -1;
            InstanceCount = 0;
        }
    }

    /// <summary>
    /// Розкладка екземплярів: набір = чанк × модель; лічильники → зсуви → матриці частин підряд
    /// (для набору b і частини p: BatchPartBase[b] + p·BatchCount[b] + індекс у наборі). Габарити чанків, висота наборів.
    /// </summary>
    [BurstCompile]
    internal struct InstanceLayoutJob : IJob
    {
        [ReadOnly] public NativeArray<PropInstance> Draw;
        [ReadOnly] public NativeArray<float4x4> PropLocal;
        [ReadOnly] public NativeArray<int> PropParts;
        [ReadOnly] public NativeArray<float2> PropSize;
        public int NumProps, ChunkRes;
        public float ChunkSize;
        public float2 Origin;
        public quaternion Fwd;

        public NativeList<float4x4> PartM;
        public NativeList<int> BatchStart, BatchCount, BatchPartBase;
        public NativeList<float> BatchHeight;
        public NativeList<float3> ChunkMin, ChunkMax;
        public NativeList<int> BatchOf, LocalIdx;

        public void Execute()
        {
            int nChunks = ChunkRes * ChunkRes;
            int nb = math.max(1, nChunks * NumProps);
            int n = Draw.Length;
            BatchStart.ResizeUninitialized(nb);
            BatchCount.ResizeUninitialized(nb);
            BatchPartBase.ResizeUninitialized(nb);
            BatchHeight.ResizeUninitialized(nb);
            ChunkMin.ResizeUninitialized(nChunks);
            ChunkMax.ResizeUninitialized(nChunks);
            BatchOf.ResizeUninitialized(n);
            LocalIdx.ResizeUninitialized(n);
            for (int b = 0; b < nb; b++) { BatchCount[b] = 0; BatchHeight[b] = 0f; }
            for (int c = 0; c < nChunks; c++) { ChunkMin[c] = new float3(float.MaxValue); ChunkMax[c] = new float3(float.MinValue); }

            // 1. набір кожного екземпляра й лічильники
            for (int i = 0; i < n; i++)
            {
                PropInstance inst = Draw[i];
                if (inst.prop < 0 || inst.prop >= NumProps || PropParts[inst.prop] == 0) { BatchOf[i] = -1; continue; }
                int cx = math.clamp((int)((inst.position.x - Origin.x) / ChunkSize), 0, ChunkRes - 1);
                int cz = math.clamp((int)((inst.position.z - Origin.y) / ChunkSize), 0, ChunkRes - 1);
                int b = (cx + cz * ChunkRes) * NumProps + inst.prop;
                BatchOf[i] = b;
                LocalIdx[i] = BatchCount[b];
                BatchCount[b] = BatchCount[b] + 1;
            }
            // 2. зсуви
            int acc = 0;
            for (int b = 0; b < nb; b++)
            {
                BatchStart[b] = acc;
                BatchPartBase[b] = acc;
                int prop = b % math.max(NumProps, 1);
                acc += BatchCount[b] * (NumProps > 0 ? PropParts[prop] : 0);
            }
            PartM.ResizeUninitialized(math.max(acc, 1));
            // 3. габарити (матриці — InstanceMatricesJob, паралельно)
            for (int i = 0; i < n; i++)
            {
                int b = BatchOf[i];
                if (b < 0) continue;
                PropInstance inst = Draw[i];
                int prop = inst.prop;

                float2 sz = PropSize[prop];
                float h = sz.x * inst.scale, r = sz.y * inst.scale + 0.5f;
                float3 c = inst.position + new float3(0f, h * 0.5f, 0f);
                float3 e = new float3(r, (math.abs(h) + 2f + r) * 0.5f, r);
                int chunk = b / NumProps;
                ChunkMin[chunk] = math.min(ChunkMin[chunk], c - e);
                ChunkMax[chunk] = math.max(ChunkMax[chunk], c + e);
                BatchHeight[b] = math.max(BatchHeight[b], h);
            }
        }
    }

    internal static class RendererConst { public const int MaxParts = PropInstanceRenderer.MaxParts; }

    /// <summary>Матриці частин екземплярів (після розкладки): BatchPartBase[b] + p·BatchCount[b] + LocalIdx[i].</summary>
    [BurstCompile]
    internal struct InstanceMatricesJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<PropInstance> Draw;
        [ReadOnly] public NativeArray<float4x4> PropLocal;
        [ReadOnly] public NativeArray<int> PropParts;
        public quaternion Fwd;
        [ReadOnly] public NativeArray<int> BatchOf, LocalIdx, BatchCount, BatchPartBase;
        [NativeDisableParallelForRestriction] public NativeArray<float4x4> PartM;

        public void Execute(int i)
        {
            int b = BatchOf[i];
            if (b < 0) return;
            PropInstance inst = Draw[i];
            int prop = inst.prop;
            float w = inst.width > 0f ? inst.width : 1f;
            float4x4 root = float4x4.TRS(inst.position, math.mul(inst.rotation, Fwd), new float3(inst.scale * w, inst.scale, inst.scale * w));
            int parts = PropParts[prop], cnt = BatchCount[b], basei = BatchPartBase[b], k = LocalIdx[i];
            for (int p = 0; p < parts; p++) PartM[basei + p * cnt + k] = math.mul(root, PropLocal[prop * RendererConst.MaxParts + p]);
        }
    }

    /// <summary>
    /// Кого анімувати (у порядку індексів): не покрив і (новий, або зсунувся, або ще ріс, коли прийшов новий набір).
    /// Нерухомі збережені — пропускаються тут, у Burst, а не керованим циклом по всіх ~200 тис.
    /// </summary>
    [BurstCompile]
    internal struct AnimCandidatesJob : IJob
    {
        [ReadOnly] public NativeArray<PropInstance> Draw;
        [ReadOnly] public NativeArray<int> BatchOf;
        [ReadOnly] public NativeArray<byte> PropCover, Kept;
        [ReadOnly] public NativeArray<int> Match;
        [ReadOnly] public NativeArray<ulong> PrevKeys;
        [ReadOnly] public NativeArray<PropInstance> PrevInst;
        [ReadOnly] public NativeParallelHashSet<ulong> Growing;
        public int Total;
        public NativeList<int> Out;

        public void Execute()
        {
            for (int i = 0; i < Total; i++)
            {
                if (BatchOf[i] < 0) continue;
                if (PropCover[Draw[i].prop] != 0) continue;
                if (Kept[i] != 0)
                {
                    int j = Match[i];
                    bool growing = Growing.Contains(PrevKeys[j]);
                    if (!growing && math.lengthsq(PrevInst[j].position - Draw[i].position) < 0.0004f) continue;
                }
                Out.Add(i);
            }
        }
    }

    /// <summary>
    /// Порівняння з попереднім набором: для кожного нового екземпляра — найближчий ще не зайнятий попередній тієї ж моделі
    /// в межах MatchDistance (той самий об'єкт, можливо трохи зсунутий). Kept/Match — знайдено (і хто),
    /// Gone — попередній без пари. Keys — точні ключі (модель + місце, 5 см) для відстеження анімацій.
    /// Три кроки: сітка попередніх (counting sort), паралельно — найближчий для кожного нового без урахування
    /// зайнятості, послідовно — розв'язати конфлікти (лише там повний пошук). Результат той самий, що й у жадібного
    /// послідовного пошуку: якщо найближчий ще вільний, жадібний узяв би саме його. Стабільна природа дає майже
    /// всім унікальну пару, тож послідовна частина — майже порожня.
    /// </summary>
    internal static class InstanceDiff
    {
        public static ulong Key(in PropInstance p)
        {
            long qx = (long)math.round(p.position.x * 20f) + (1L << 23);
            long qz = (long)math.round(p.position.z * 20f) + (1L << 23);
            return ((ulong)(uint)(p.prop & 0xFFFF) << 48) | (((ulong)qx & 0xFFFFFFUL) << 24) | ((ulong)qz & 0xFFFFFFUL);
        }

        public static void Run(NativeArray<PropInstance> all, NativeArray<PropInstance> prev, NativeArray<ulong> keys, NativeArray<byte> kept,
                               NativeArray<int> match, NativeArray<byte> gone, NativeReference<int> keptCount, float matchDistance, float arenaSize)
        {
            var grid = new DiffGrid(arenaSize, matchDistance);
            int nc = grid.dim.x * grid.dim.y;
            var start = new NativeArray<int>(nc + 1, Allocator.TempJob, NativeArrayOptions.ClearMemory);
            var order = new NativeArray<int>(math.max(prev.Length, 1), Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var prop = new NativeArray<int>(all.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var h = new DiffGridJob { Prev = prev, Grid = grid, Start = start, Order = order }.Schedule();
            h = new DiffProposeJob { All = all, Prev = prev, Grid = grid, Start = start, Order = order, Keys = keys, Proposal = prop }.Schedule(all.Length, 512, h);
            h = new DiffResolveJob
            {
                All = all, Prev = prev, Grid = grid, Start = start, Order = order, Proposal = prop,
                Kept = kept, Match = match, Gone = gone, KeptCount = keptCount,
            }.Schedule(h);
            h.Complete();
            prop.Dispose(); start.Dispose(); order.Dispose();
        }
    }

    internal struct DiffGrid
    {
        public float2 lo;
        public float cell, r2;
        public int2 dim;

        /// <summary>Сітка на всю арену (+2 м запасу): без керованого проходу по всіх екземплярах заради меж.</summary>
        public DiffGrid(float arenaSize, float matchDistance)
        {
            float half = math.max(arenaSize, 1f) * 0.5f + 2f;
            float2 a = -half, b = half;
            lo = a;
            r2 = matchDistance * matchDistance;
            cell = math.max(math.max(matchDistance, 0.25f), math.cmax(b - a) / 1024f);
            dim = math.max((int2)math.ceil((b - a) / cell) + 1, 1);
        }

        public int2 CellOf(float2 xz) => (int2)math.floor((xz - lo) / cell);

        /// <summary>Найближчий попередній тієї ж моделі в межах r2 (used — пропускати зайняті; default — не пропускати).</summary>
        public int Nearest(in PropInstance q, NativeArray<PropInstance> prev, NativeArray<int> start, NativeArray<int> order, NativeArray<byte> used)
        {
            if (prev.Length == 0) return -1;
            int2 c = math.clamp(CellOf(q.position.xz), 0, dim - 1);
            int best = -1;
            float bd = r2;
            bool checkUsed = used.IsCreated;
            for (int dz = -1; dz <= 1; dz++)
            {
                int z = c.y + dz;
                if (z < 0 || z >= dim.y) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = c.x + dx;
                    if (x < 0 || x >= dim.x) continue;
                    int ci = x + z * dim.x;
                    for (int k = start[ci]; k < start[ci + 1]; k++)
                    {
                        int j = order[k];
                        if (prev[j].prop != q.prop || (checkUsed && used[j] != 0)) continue;
                        float dd = math.lengthsq(prev[j].position.xz - q.position.xz);
                        if (dd <= bd) { bd = dd; best = j; }
                    }
                }
            }
            return best;
        }

    }

    [BurstCompile]
    internal struct DiffGridJob : IJob
    {
        [ReadOnly] public NativeArray<PropInstance> Prev;
        public DiffGrid Grid;
        public NativeArray<int> Start, Order;

        public void Execute()
        {
            int n = Prev.Length, nc = Grid.dim.x * Grid.dim.y;
            var start = Start; var order = Order;
            var cellOf = new NativeArray<int>(math.max(n, 1), Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < n; i++)
            {
                int2 c = math.clamp(Grid.CellOf(Prev[i].position.xz), 0, Grid.dim - 1);   // поза ареною — у крайню клітинку
                int ci = c.x + c.y * Grid.dim.x;
                cellOf[i] = ci;
                start[ci + 1] = start[ci + 1] + 1;
            }
            for (int c = 0; c < nc; c++) start[c + 1] = start[c + 1] + start[c];
            var fill = new NativeArray<int>(nc, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (int i = 0; i < n; i++) { int ci = cellOf[i]; order[start[ci] + fill[ci]] = i; fill[ci] = fill[ci] + 1; }
            fill.Dispose();
            cellOf.Dispose();
        }
    }

    [BurstCompile]
    internal struct DiffProposeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<PropInstance> All;
        [ReadOnly] public NativeArray<PropInstance> Prev;
        public DiffGrid Grid;
        [ReadOnly] public NativeArray<int> Start, Order;
        [WriteOnly] public NativeArray<ulong> Keys;
        [WriteOnly] public NativeArray<int> Proposal;

        public void Execute(int i)
        {
            PropInstance q = All[i];
            Keys[i] = InstanceDiff.Key(q);
            Proposal[i] = Grid.Nearest(q, Prev, Start, Order, default);
        }
    }

    [BurstCompile]
    internal struct DiffResolveJob : IJob
    {
        [ReadOnly] public NativeArray<PropInstance> All;
        [ReadOnly] public NativeArray<PropInstance> Prev;
        public DiffGrid Grid;
        [ReadOnly] public NativeArray<int> Start, Order;
        [ReadOnly] public NativeArray<int> Proposal;
        public NativeArray<byte> Kept;
        public NativeArray<int> Match;
        public NativeArray<byte> Gone;
        public NativeReference<int> KeptCount;

        public void Execute()
        {
            int nPrev = Prev.Length;
            var used = new NativeArray<byte>(math.max(nPrev, 1), Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (int i = 0; i < nPrev; i++) Gone[i] = 1;
            int kept = 0;
            for (int i = 0; i < All.Length; i++)
            {
                int best = Proposal[i];
                if (best >= 0 && used[best] != 0) best = Grid.Nearest(All[i], Prev, Start, Order, used);   // зайнятий — повний пошук, як у жадібного
                if (best >= 0)
                {
                    used[best] = 1;
                    Gone[best] = 0;
                    Kept[i] = 1;
                    Match[i] = best;
                    kept++;
                }
                else { Kept[i] = 0; Match[i] = -1; }
            }
            KeptCount.Value = kept;
            used.Dispose();
        }
    }

    /// <summary>Щокадровий крок анімацій екземплярів (поява з відскоком, зникнення, переїзд) — матриці частин у PartM.</summary>
    [BurstCompile]
    internal struct AnimTickJob : IJob
    {
        public NativeList<PropInstanceRenderer.Anim> Anims;
        public NativeList<ulong> DoneGrow;
        public NativeArray<float4x4> PartM;
        [ReadOnly] public NativeArray<float4x4> PropLocal;
        [ReadOnly] public NativeArray<int> PropParts, BatchCount, BatchPartBase;
        public int NumProps;
        public float Now, MoveTime, AppearTime, VanishTime;

        public void Execute()
        {
            for (int i = Anims.Length - 1; i >= 0; i--)
            {
                var a = Anims[i];
                float dur = a.move != 0 ? MoveTime : a.grow != 0 ? AppearTime : VanishTime;
                float t = math.saturate((Now - a.start) / dur);
                float4x4 root;
                if (a.move != 0)
                {
                    float e = t * t * (3f - 2f * t);
                    root = float4x4.TRS(math.lerp(a.from, a.pos, e), a.rot, a.scale);
                }
                else
                {
                    float sc = a.grow != 0 ? EaseOutBack(t) : 1f - t * t;
                    root = sc <= 1e-4f ? float4x4.zero : float4x4.TRS(a.pos, a.rot, a.scale * sc);
                }
                WriteParts(a.batch, a.index, root);
                if (t >= 1f)
                {
                    if (a.grow != 0) DoneGrow.Add(a.key);
                    Anims.RemoveAtSwapBack(i);
                }
            }
        }

        private void WriteParts(int b, int k, float4x4 root)
        {
            if (b < 0 || b >= BatchCount.Length) return;
            int prop = b % NumProps;
            int parts = PropParts[prop], cnt = BatchCount[b], basei = BatchPartBase[b];
            bool zero = root.c3.w == 0f;
            for (int p = 0; p < parts; p++)
                PartM[basei + p * cnt + k] = zero ? float4x4.zero : math.mul(root, PropLocal[prop * RendererConst.MaxParts + p]);
        }

        private static float EaseOutBack(float t)
        {
            if (t <= 0f) return 0f;
            const float c1 = 1.2f, c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }
    }

    /// <summary>Спільні властивості матеріалу Cora/Prop для моделі (і для інстансів, і для GameObject).</summary>
    public static class PropMaterialProps
    {
        public static readonly int ToneGroupId = Shader.PropertyToID("_ToneGroup");
        public static readonly int PropHeightId = Shader.PropertyToID("_PropHeight");
        public static readonly int WindAmountId = Shader.PropertyToID("_WindAmount");
        public static readonly int HasVertexMaskId = Shader.PropertyToID("_HasVertexMask");
        public static readonly int BurialId = Shader.PropertyToID("_Burial");
        public static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        public static readonly int VertexAlbedoId = Shader.PropertyToID("_VertexAlbedo");
        /// <summary>Світло у вікнах цього об'єкта (емісія маски B): 0 — темно, 1 — світиться.</summary>
        public static readonly int LightsOnId = Shader.PropertyToID("_LightsOn");
        public static readonly int MossId = Shader.PropertyToID("_Moss");
        public static readonly int CrystalTintId = Shader.PropertyToID("_CrystalTint");
        public static readonly int FloatsId = Shader.PropertyToID("_Floats");

        public static void Fill(MaterialPropertyBlock mpb, PropEntry entry, PropTraits traits, bool vertexColors)
        {
            mpb.SetFloat(ToneGroupId, (float)traits.tone);
            mpb.SetFloat(PropHeightId, entry != null ? entry.Height : traits.size.z);
            mpb.SetFloat(WindAmountId, traits.wind);
            mpb.SetFloat(HasVertexMaskId, vertexColors ? 1f : 0f);
            mpb.SetFloat(BurialId, traits.burial);
            mpb.SetFloat(VertexAlbedoId, 0f);
            mpb.SetColor(BaseColorId, Color.white);
            mpb.SetFloat(LightsOnId, 0f);
            mpb.SetFloat(MossId, traits.moss);
            mpb.SetFloat(CrystalTintId, traits.crystalTint ? 1f : 0f);
            mpb.SetFloat(FloatsId, traits.floats ? 1f : 0f);
        }
    }
}
