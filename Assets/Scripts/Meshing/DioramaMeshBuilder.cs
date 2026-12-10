using System;
using Cora.Shape;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Meshing
{
    /// <summary>
    /// Асинхронно будує меш діорами з <see cref="WorldShape"/> ланцюжком Burst-джобів.
    /// Одночасно виконується не більше однієї збірки; поки вона йде, на екрані лишається попередній меш
    /// (природний подвійний буфер). Буфери перевикористовуються між збірками.
    /// </summary>
    public sealed class DioramaMeshBuilder : IDisposable
    {
        private NativeArray<float> _heights;
        private NativeArray<float> _grounds;
        private NativeArray<float> _channels;
        private NativeArray<float> _finalGrounds;   // земля з островами й зануренням (для DensityJob)
        private NativeArray<float4> _islandCols;    // частини островів по стовпчиках (для DensityJob)
        private NativeArray<float> _density;
        private NativeArray<uint> _cellData;
        private NativeArray<int> _cellIndex;

        private NativeList<float3> _vertices;
        private NativeList<uint> _flags;
        private NativeList<int> _vertexCells;
        private NativeList<int> _indices;
        private NativeList<float3> _normals;
        private NativeList<Color32> _colors;
        private NativeList<float4> _masks;

        private JobHandle _handle;

        /// <summary>Чи виконується збірка.</summary>
        public bool IsRunning { get; private set; }

        // Поля, а не авто-властивості: звертання до властивості копіює всю форму (~6.7 КБ) щоразу.
        private WorldShape _shape;
        private GridInfo _grid;

        /// <summary>Форма й сітка збірки, що виконується / щойно завершилась.</summary>
        public ref readonly WorldShape Shape => ref _shape;
        public GridInfo Grid => _grid;

        /// <summary>Скільки вершин і трикутників у останньому мешi.</summary>
        public int VertexCount { get; private set; }
        public int TriangleCount { get; private set; }

        public DioramaMeshBuilder()
        {
            _vertices = new NativeList<float3>(16384, Allocator.Persistent);
            _flags = new NativeList<uint>(16384, Allocator.Persistent);
            _vertexCells = new NativeList<int>(16384, Allocator.Persistent);
            _indices = new NativeList<int>(65536, Allocator.Persistent);
            _normals = new NativeList<float3>(16384, Allocator.Persistent);
            _colors = new NativeList<Color32>(16384, Allocator.Persistent);
            _masks = new NativeList<float4>(16384, Allocator.Persistent);
        }

        // Зрізи буферів поточної збірки (між RunHeights і ScheduleSurface).
        private NativeArray<float> _hHeights, _hGrounds, _hChannels, _hFinal;
        private NativeArray<float4> _hIslands;
        private int _islandStride;
        private bool _heightsReady;

        /// <summary>Запускає збірку без тераформу. Не викликай, поки <see cref="IsRunning"/> == true.</summary>
        public void Schedule(in WorldShape shape, GridInfo grid, bool flipWinding, float aoDistance)
        {
            RunHeights(shape, grid);
            ScheduleSurface(flipWinding, aoDistance, null);
        }

        /// <summary>
        /// Крок 1 збірки (синхронно): висоти стовпчиків. Після нього доступні базові висоти землі
        /// (<see cref="TryGetGroundCache"/>) — на них планується сцена, і лише потім <see cref="ScheduleSurface"/>.
        /// </summary>
        /// <param name="caveGrid">false — форма та сама, що в попередній збірці: сітки печери й островів не перераховувати.</param>
        public void RunHeights(in WorldShape shape, GridInfo grid, bool caveGrid = true)
        {
            if (IsRunning) throw new InvalidOperationException("Попередня збірка ще не завершена.");

            _shape = shape;
            _grid = grid;

            int columns = grid.nx * grid.nz;
            int islandStride = shape.islands.Length;
            _islandStride = islandStride;

            EnsureCapacity(ref _heights, columns);
            EnsureCapacity(ref _grounds, columns);
            EnsureCapacity(ref _channels, columns);
            EnsureCapacity(ref _finalGrounds, columns);
            EnsureCapacity(ref _islandCols, math.max(columns * islandStride, 1));

            // Масиви можуть бути більшими за потрібне — джобам передаємо точні зрізи.
            _hHeights = _heights.GetSubArray(0, columns);
            _hGrounds = _grounds.GetSubArray(0, columns);
            _hChannels = _channels.GetSubArray(0, columns);
            _hFinal = _finalGrounds.GetSubArray(0, columns);
            _hIslands = _islandCols.GetSubArray(0, columns * islandStride);

            using (CoraTiming.Measure("Mesh.Heights+Cave/IslandGrid"))
            {
                JobHandle hj = new HeightJob
                {
                    Shape = shape, Grid = grid, IslandStride = islandStride,
                    Heights = _hHeights, Grounds = _hGrounds, Channels = _hChannels,
                    FinalGrounds = _hFinal, IslandCols = _hIslands,
                }.Schedule(columns, 64);
                JobHandle cj = default, ij = default;
                bool cave = caveGrid && _cave.Schedule(shape, out cj);       // паралельно з висотами
                bool isl = caveGrid && _islands.Schedule(shape, out ij);
                JobHandle.CombineDependencies(hj, cj, ij).Complete();
                if (cave) _cave.Finish();
                if (isl) _islands.Finish();
            }
            _heightsReady = true;
        }

        /// <summary>
        /// Крок 2 збірки (асинхронно): тераформ (якщо є) → поле → Surface Nets → атрибути вершин.
        /// Растр тераформу має жити до завершення збірки (не змінюй його, поки <see cref="IsRunning"/>).
        /// </summary>
        public void ScheduleSurface(bool flipWinding, float aoDistance, TerraformRaster terraform)
        {
            if (IsRunning) throw new InvalidOperationException("Попередня збірка ще не завершена.");
            if (!_heightsReady) throw new InvalidOperationException("Спершу RunHeights.");
            _heightsReady = false;

            WorldShape shape = _shape;
            GridInfo grid = _grid;
            int islandStride = _islandStride;
            var heights = _hHeights;
            var grounds = _hGrounds;
            var channels = _hChannels;
            var finalGrounds = _hFinal;
            var islandCols = _hIslands;

            EnsureCapacity(ref _density, grid.SampleCount);
            EnsureCapacity(ref _cellData, grid.CellCount);
            EnsureCapacity(ref _cellIndex, grid.CellCount);
            var density = _density.GetSubArray(0, grid.SampleCount);
            var cellData = _cellData.GetSubArray(0, grid.CellCount);
            var cellIndex = _cellIndex.GetSubArray(0, grid.CellCount);

            JobHandle h = default;
            if (terraform != null && !terraform.IsEmpty && terraform.data.IsCreated)
            {
                h = new TerraformJob
                {
                    Grid = grid, Info = terraform.info, Data = terraform.data, FinalGrounds = finalGrounds,
                }.Schedule(finalGrounds.Length, 128);
            }

            if (!_noPads.IsCreated)
            {
                _noPads = new NativeArray<TerraformPad>(1, Allocator.Persistent);
                _noPadCols = new NativeArray<int2>(1, Allocator.Persistent);
                _noPadIdx = new NativeArray<int>(1, Allocator.Persistent);
            }
            bool pads = terraform != null && terraform.pads.IsCreated && terraform.padCount > 0;
            if (pads) using (CoraTiming.Measure("Mesh.PadIndex")) pads = BuildPadIndex(terraform, grid);
            h = new DensityJob
            {
                Shape = shape, Grid = grid, IslandStride = islandStride,
                FinalGrounds = finalGrounds, IslandCols = islandCols, Density = density,
                Pads = pads ? terraform.pads : _noPads, PadCount = pads ? terraform.padCount : 0,
                PadCols = pads ? _padCols : _noPadCols, PadIdx = pads ? _padIdx : _noPadIdx,
            }.Schedule(density.Length, 512, h);

            h = new CellVertexJob { Grid = grid, Density = density, CellData = cellData }
                .Schedule(cellData.Length, 512, h);

            h = new CompactJob
            {
                Grid = grid,
                FlipWinding = flipWinding,
                Density = density,
                CellData = cellData,
                CellIndex = cellIndex,
                Vertices = _vertices,
                Flags = _flags,
                VertexCells = _vertexCells,
                Indices = _indices,
                Normals = _normals,
                Colors = _colors,
                Masks = _masks,
            }.Schedule(h);

            h = new VertexAttributesJob
            {
                Shape = shape,
                Grid = grid,
                AoDistance = aoDistance,
                Heights = heights,
                Grounds = grounds,
                Channels = channels,
                Vertices = _vertices.AsDeferredJobArray(),
                Flags = _flags.AsDeferredJobArray(),
                Normals = _normals.AsDeferredJobArray(),
                Colors = _colors.AsDeferredJobArray(),
                Masks = _masks.AsDeferredJobArray(),
            }.Schedule(_vertices, 64, h);

            _handle = h;
            IsRunning = true;
            JobHandle.ScheduleBatchedJobs();
        }

        /// <summary>
        /// Якщо збірка завершилась — копіює результат у <paramref name="mesh"/> і повертає true.
        /// Не блокує головний потік, поки джоби працюють.
        /// </summary>
        public bool TryComplete(Mesh mesh)
        {
            if (!IsRunning || !_handle.IsCompleted) return false;
            _handle.Complete();
            IsRunning = false;

            using var _ = CoraTiming.Measure("Mesh.Upload");
            CoraTiming.Add("Збірок мешу, з прев'ю (шт.)", 1);
            mesh.Clear();
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(_vertices.AsArray());
            mesh.SetNormals(_normals.AsArray());
            mesh.SetColors(_colors.AsArray());
            mesh.SetUVs(1, _masks.AsArray());
            mesh.SetIndices(_indices.AsArray(), MeshTopology.Triangles, 0, true);

            VertexCount = _vertices.Length;
            TriangleCount = _indices.Length / 3;
            return true;
        }

        /// <summary>
        /// Висота поверхні землі в точці xz з кешу останньої збірки (білінійно).
        /// Доступно лише поки нова збірка не запущена (напр., в обробнику MeshRebuilt).
        /// </summary>
        public bool TrySampleGround(float2 xz, out float height)
        {
            height = 0f;
            if (IsRunning || !_grounds.IsCreated || _grid.nx < 2) return false;
            height = _shape.GroundFromBase(xz, GroundCache.SampleBase(_grid, _grounds, xz));
            return true;
        }

        /// <summary>
        /// Висота землі так, як її показує меш: з тераформом плану (дворики, дороги, пляжики в каньйоні, тераси) —
        /// білінійно по стовпчиках сітки (та сама роздільність, що й меш). Валідно в обробнику MeshRebuilt.
        /// </summary>
        public bool TrySampleSurfaceGround(float2 xz, out float height)
        {
            height = 0f;
            if (IsRunning || !_finalGrounds.IsCreated || _grid.nx < 2) return false;
            height = GroundCache.SampleBase(_grid, _finalGrounds, xz);
            return true;
        }

        /// <summary>
        /// Базові висоти землі останньої збірки (nx·nz) — для Burst-джобів, яким потрібен <see cref="TrySampleGround"/>.
        /// Доступно лише поки нова збірка не запущена; джоб з цим масивом треба завершити до наступної збірки.
        /// </summary>
        /// <summary>Висоти поверхні землі з тераформом (nx·nz) останньої збірки; лише поки нова збірка не запущена.</summary>
        public bool TryGetSurfaceGrounds(out NativeArray<float> grounds, out GridInfo grid)
        {
            grid = _grid;
            grounds = default;
            if (IsRunning || !_finalGrounds.IsCreated || _grid.nx < 2) return false;
            grounds = _finalGrounds.GetSubArray(0, _grid.nx * _grid.nz);
            return true;
        }

        public bool TryGetGroundCache(out NativeArray<float> grounds, out GridInfo grid)
        {
            grid = _grid;
            grounds = default;
            if (IsRunning || !_grounds.IsCreated || _grid.nx < 2) return false;
            grounds = _grounds.GetSubArray(0, _grid.nx * _grid.nz);
            return true;
        }

        /// <summary>
        /// Копіює поверхню останнього мешу (вершини, нормалі, маски, кольори, індекси) і базові висоти землі
        /// у чужі списки — для розсіювання природи у власному джобі. Доступно лише поки нова збірка не запущена
        /// (напр., в обробнику MeshRebuilt).
        /// </summary>
        public bool TryCopySurface(NativeList<float3> vertices, NativeList<float3> normals, NativeList<float4> masks,
                                   NativeList<Color32> colors, NativeList<int> indices, NativeList<float> grounds)
        {
            if (IsRunning || !_vertices.IsCreated || !_grounds.IsCreated || _grid.nx < 2) return false;
            CopyList(_vertices, vertices);
            CopyList(_normals, normals);
            CopyList(_masks, masks);
            CopyList(_colors, colors);
            CopyList(_indices, indices);
            int columns = _grid.nx * _grid.nz;
            grounds.ResizeUninitialized(columns);
            NativeArray<float>.Copy(_grounds, 0, grounds.AsArray(), 0, columns);
            return true;
        }

        private static void CopyList<T>(NativeList<T> src, NativeList<T> dst) where T : unmanaged
        {
            dst.ResizeUninitialized(src.Length);
            if (src.Length > 0) NativeArray<T>.Copy(src.AsArray(), dst.AsArray(), src.Length);
        }

        /// <summary>Чекає завершення поточної збірки (використовуй лише при вимиканні).</summary>
        public void CompleteImmediately()
        {
            if (!IsRunning) return;
            _handle.Complete();
            IsRunning = false;
        }

        public void Dispose()
        {
            _handle.Complete();
            IsRunning = false;
            if (_heights.IsCreated) _heights.Dispose();
            if (_grounds.IsCreated) _grounds.Dispose();
            if (_channels.IsCreated) _channels.Dispose();
            if (_finalGrounds.IsCreated) _finalGrounds.Dispose();
            if (_islandCols.IsCreated) _islandCols.Dispose();
            if (_density.IsCreated) _density.Dispose();
            if (_cellData.IsCreated) _cellData.Dispose();
            if (_cellIndex.IsCreated) _cellIndex.Dispose();
            if (_vertices.IsCreated) _vertices.Dispose();
            if (_flags.IsCreated) _flags.Dispose();
            if (_vertexCells.IsCreated) _vertexCells.Dispose();
            if (_indices.IsCreated) _indices.Dispose();
            if (_normals.IsCreated) _normals.Dispose();
            if (_colors.IsCreated) _colors.Dispose();
            if (_masks.IsCreated) _masks.Dispose();
            if (_noPads.IsCreated) _noPads.Dispose();
            if (_noPadCols.IsCreated) _noPadCols.Dispose();
            if (_noPadIdx.IsCreated) _noPadIdx.Dispose();
            if (_padCols.IsCreated) _padCols.Dispose();
            if (_padIdx.IsCreated) _padIdx.Dispose();
            _cave.Dispose();
            _islands.Dispose();
        }

        private NativeArray<TerraformPad> _noPads;
        private NativeArray<int2> _noPadCols;
        private NativeArray<int2> _padCols;
        private NativeArray<int> _padIdx;
        private int[] _padCount = new int[0];

        /// <summary>
        /// Які подушки зачіпають кожен стовпчик сітки (коло сліду з м'яким краєм + клітинка запасу). Раніше кожна з ~3 млн
        /// точок поля перебирала всі подушки (до 96) — на островах із десятками хат це 45–90 мс роботи ядер на збірку.
        /// </summary>
        private bool BuildPadIndex(TerraformRaster t, GridInfo g)
        {
            int cols = g.nx * g.nz;
            if (_padCount.Length != cols) _padCount = new int[cols];
            else System.Array.Clear(_padCount, 0, cols);
            if (!_padCols.IsCreated || _padCols.Length < cols)
            {
                if (_padCols.IsCreated) _padCols.Dispose();
                _padCols = new NativeArray<int2>(cols, Allocator.Persistent);
            }
            int total = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (total == 0) return false;
                    if (!_padIdx.IsCreated || _padIdx.Length < total)
                    {
                        if (_padIdx.IsCreated) _padIdx.Dispose();
                        _padIdx = new NativeArray<int>(math.max(total, 256), Allocator.Persistent);
                    }
                    int acc = 0;
                    for (int c = 0; c < cols; c++) { _padCols[c] = new int2(acc, 0); acc += _padCount[c]; }
                }
                for (int k = 0; k < t.padCount; k++)
                {
                    TerraformPad pd = t.pads[k];
                    float reach = pd.Reach + g.cell;
                    int x0 = math.max(0, (int)math.floor((pd.a.x - reach - g.origin.x) / g.cell));
                    int x1 = math.min(g.nx - 1, (int)math.ceil((pd.a.x + reach - g.origin.x) / g.cell));
                    int z0 = math.max(0, (int)math.floor((pd.a.y - reach - g.origin.z) / g.cell));
                    int z1 = math.min(g.nz - 1, (int)math.ceil((pd.a.y + reach - g.origin.z) / g.cell));
                    for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int c = x + z * g.nx;
                        if (pass == 0) { _padCount[c]++; total++; }
                        else { int2 r = _padCols[c]; _padIdx[r.x + r.y] = k; _padCols[c] = new int2(r.x, r.y + 1); }
                    }
                }
            }
            return true;
        }

        private NativeArray<int> _noPadIdx;
        private readonly CaveGrid _cave = new CaveGrid();
        private readonly IslandGrid _islands = new IslandGrid();
        /// <summary>Верхи островів форми останнього RunHeights (план, водоспади, карта погоди).</summary>
        public IslandGrid Islands => _islands;
        /// <summary>Дно й стеля печери форми останнього RunHeights (спільні для плану й водоспадів).</summary>
        public CaveGrid Cave => _cave;

        private static void EnsureCapacity<T>(ref NativeArray<T> array, int length) where T : struct
        {
            if (array.IsCreated && array.Length >= length) return;
            if (array.IsCreated) array.Dispose();
            // Запас 25%, щоб не перевиділяти при кожній дрібній зміні сітки.
            array = new NativeArray<T>(Mathf.CeilToInt(length * 1.25f), Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }
    }

    /// <summary>Білінійна вибірка 2D-кешу базових висот землі (спільна для головного потоку й Burst-джобів).</summary>
    public static class GroundCache
    {
        public static float SampleBase(in GridInfo g, NativeArray<float> grounds, float2 xz)
        {
            float gx = math.clamp((xz.x - g.origin.x) / g.cell, 0f, g.nx - 1.001f);
            float gz = math.clamp((xz.y - g.origin.z) / g.cell, 0f, g.nz - 1.001f);
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int i00 = x0 + g.nx * z0;
            return math.lerp(math.lerp(grounds[i00], grounds[i00 + 1], fx),
                             math.lerp(grounds[i00 + g.nx], grounds[i00 + g.nx + 1], fx), fz);
        }
    }
}
