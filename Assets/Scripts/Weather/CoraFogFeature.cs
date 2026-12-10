using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Cora.Weather
{
    /// <summary>
    /// Туман штилю, мла бурі, веселка, марево пустелі (шейдер Hidden/Cora/Fog) — Етап 2: об'ємний туман.
    ///   Прохід 1 «Volumetric» у ¼ роздільності (за замовчуванням): 16 кроків по променю всередині арени — оптична товща
    ///     і частка, освітлена сонцем (тінь сонця + тіні хмар) → промені світла в тумані. ~0.3–0.6 мс на 1080p.
    ///   Проходи 2–3: розмиття 7+7 відліків з урахуванням глибини (у ¼ роздільності — копійки) → без «квадратиків».
    ///   Прохід 0 «Composite» у повній роздільності: підвищення з урахуванням глибини + кольори.
    /// Додається ОДИН раз: URP Renderer (PC_Renderer) → Add Renderer Feature → Cora Fog Feature (уже додано — лише замінити файл).
    /// Коли туману, мли, веселки й марева немає — жоден прохід не ставиться в чергу (нуль витрат).
    /// Коли є лише веселка / марево — тільки прохід 0, без об'ємного.
    /// </summary>
    public class CoraFogFeature : ScriptableRendererFeature
    {
        [Tooltip("Hidden/Cora/Fog. Якщо порожньо — знайдеться за назвою (у збірці вкажи явно).")]
        [SerializeField] private Shader shader;
        [Tooltip("Після прозорих (вода й опади вже намальовані) і до постобробки.")]
        [SerializeField] private RenderPassEvent passEvent = RenderPassEvent.BeforeRenderingPostProcessing;
        [Tooltip("Кроків по променю в об'ємному проході. 16 — баланс; 24–32 — менше шуму, дорожче.")]
        [Range(6, 48)] [SerializeField] private int volumetricSteps = 16;
        [Tooltip("У скільки разів менша роздільність об'ємного проходу (4 = ¼ по кожній осі = 1/16 пікселів).")]
        [Range(1, 8)] [SerializeField] private int volumetricDivisor = 4;

        private Material _material;
        private FogPass _pass;

        private static readonly int FogId = Shader.PropertyToID("_Wx_Fog");
        private static readonly int PrecipId = Shader.PropertyToID("_Wx_Precip");
        private static readonly int SandId = Shader.PropertyToID("_Wx_Sand");
        private static readonly int AshId = Shader.PropertyToID("_Wx_Ash");
        private static readonly int MirageId = Shader.PropertyToID("_Wx_Mirage");
        private static readonly int RainbowId = Shader.PropertyToID("_Wx_Rainbow");
        private static readonly int VerticalityId = Shader.PropertyToID("_World_Verticality");

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        public override void Create()
        {
            if (shader == null) shader = Shader.Find("Hidden/Cora/Fog");
            if (shader != null && _material == null) _material = CoreUtils.CreateEngineMaterial(shader);
            _pass = new FogPass { renderPassEvent = passEvent };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_material == null) return;
            var type = renderingData.cameraData.cameraType;
            if (type == CameraType.Preview || type == CameraType.Reflection) return;
            float vtc = Shader.GetGlobalFloat(VerticalityId);
            float fog = Shader.GetGlobalFloat(FogId) + Shader.GetGlobalFloat(PrecipId)
                      + Shader.GetGlobalFloat(SandId) + Shader.GetGlobalFloat(AshId)
                      + Mathf.Max(Smooth(0.78f, 1f, -vtc), Smooth(0.78f, 1f, vtc));   // серпанок розчинення світу
            float extra = Shader.GetGlobalFloat(MirageId) + Shader.GetGlobalFloat(RainbowId);
            if (fog + extra < 0.002f) return;
            // Кроків по променю — від густоти: легкий серпанок не потребує повних 16 (шум однаково ховає розмиття).
            int steps = Mathf.Max(6, Mathf.RoundToInt(Mathf.Lerp(volumetricSteps * 0.5f, volumetricSteps, Smooth(0.05f, 0.5f, fog))));
            _pass.Setup(_material, fog >= 0.002f, steps, volumetricDivisor);
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_material);
            _material = null;
        }

        private sealed class FogPass : ScriptableRenderPass
        {
            private static readonly int VolTexId = Shader.PropertyToID("_CoraVolTex");
            private static readonly int VolTexelId = Shader.PropertyToID("_CoraVolTexel");
            private static readonly int VolOnId = Shader.PropertyToID("_CoraVolOn");
            private static readonly int VolStepsId = Shader.PropertyToID("_CoraVolSteps");
            private static readonly Vector4 ScaleBias = new Vector4(1f, 1f, 0f, 0f);

            private Material _material;
            private bool _volumetric;
            private int _steps, _divisor;

            private sealed class VolData
            {
                public Material material;
                public float steps;
                public Vector4 texel;
            }

            private sealed class BlurData
            {
                public Material material;
                public TextureHandle source;
                public int pass;
            }

            private sealed class CompositeData
            {
                public Material material;
                public TextureHandle source;
                public bool hasVol;
            }

            public void Setup(Material material, bool volumetric, int steps, int divisor)
            {
                _material = material;
                _volumetric = volumetric;
                _steps = steps;
                _divisor = Mathf.Max(1, divisor);
                requiresIntermediateTexture = true;
            }

            // Розмиття по одній осі (проходи 2 / 3 шейдера): джерело — через _BlitTexture (свій блок властивостей на кожен виклик).
            private void AddBlur(RenderGraph renderGraph, TextureHandle src, TextureHandle dst, TextureHandle depth, int pass, string name, bool publish)
            {
                using (var builder = renderGraph.AddRasterRenderPass<BlurData>(name, out var data))
                {
                    data.material = _material;
                    data.source = src;
                    data.pass = pass;
                    builder.UseTexture(src);
                    if (depth.IsValid()) builder.UseTexture(depth);
                    builder.UseAllGlobalTextures(true);
                    builder.SetRenderAttachment(dst, 0, AccessFlags.Write);
                    if (publish) builder.SetGlobalTextureAfterPass(dst, VolTexId);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((BlurData d, RasterGraphContext ctx) =>
                        Blitter.BlitTexture(ctx.cmd, d.source, ScaleBias, d.material, d.pass));
                }
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resourceData = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                if (resourceData.isActiveTargetBackBuffer) return;

                TextureHandle source = resourceData.activeColorTexture;
                TextureHandle depth = resourceData.cameraDepthTexture;
                TextureHandle shadows = resourceData.mainShadowsTexture;

                // ---------- Прохід 1: об'ємний, низька роздільність; 2–3: розмиття з урахуванням глибини ----------
                TextureHandle volA = TextureHandle.nullHandle;
                if (_volumetric)
                {
                    var camDesc = cameraData.cameraTargetDescriptor;
                    int w = Mathf.Max(1, camDesc.width / _divisor), h = Mathf.Max(1, camDesc.height / _divisor);
                    var vDesc = new RenderTextureDescriptor(w, h, GraphicsFormat.R16G16B16A16_SFloat, 0)
                    {
                        msaaSamples = 1,
                        useMipMap = false,
                        autoGenerateMips = false
                    };
                    volA = UniversalRenderer.CreateRenderGraphTexture(renderGraph, vDesc, "_CoraVolA", false, FilterMode.Bilinear);
                    TextureHandle volB = UniversalRenderer.CreateRenderGraphTexture(renderGraph, vDesc, "_CoraVolB", false, FilterMode.Bilinear);

                    using (var builder = renderGraph.AddRasterRenderPass<VolData>("Cora Fog Volumetric", out var data))
                    {
                        data.material = _material;
                        data.steps = _steps;
                        data.texel = new Vector4(1f / w, 1f / h, w, h);
                        builder.SetRenderAttachment(volA, 0, AccessFlags.Write);
                        if (depth.IsValid()) builder.UseTexture(depth);
                        if (shadows.IsValid()) builder.UseTexture(shadows);
                        builder.UseAllGlobalTextures(true);
                        builder.AllowGlobalStateModification(true);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc((VolData d, RasterGraphContext ctx) =>
                        {
                            ctx.cmd.SetGlobalFloat(VolStepsId, d.steps);
                            ctx.cmd.SetGlobalVector(VolTexelId, d.texel);
                            Blitter.BlitTexture(ctx.cmd, ScaleBias, d.material, 1);
                        });
                    }
                    AddBlur(renderGraph, volA, volB, depth, 2, "Cora Fog Blur H", false);
                    AddBlur(renderGraph, volB, volA, depth, 3, "Cora Fog Blur V", true);
                }

                // ---------- Прохід 0: композит, повна роздільність ----------
                TextureDesc desc = renderGraph.GetTextureDesc(source);
                desc.name = "_CoraFogColor";
                desc.clearBuffer = false;
                TextureHandle destination = renderGraph.CreateTexture(desc);

                using (var builder = renderGraph.AddRasterRenderPass<CompositeData>("Cora Fog Composite", out var data))
                {
                    data.material = _material;
                    data.source = source;
                    data.hasVol = _volumetric;
                    builder.UseTexture(source);
                    if (_volumetric) builder.UseTexture(volA);
                    if (depth.IsValid()) builder.UseTexture(depth);
                    builder.UseAllGlobalTextures(true);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                    builder.SetRenderFunc((CompositeData d, RasterGraphContext ctx) =>
                    {
                        ctx.cmd.SetGlobalFloat(VolOnId, d.hasVol ? 1f : 0f);
                        Blitter.BlitTexture(ctx.cmd, d.source, ScaleBias, d.material, 0);
                    });
                }

                resourceData.cameraColor = destination;
            }
        }
    }
}
