using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Framework.Assets;
using Nova.Framework.Rendering;
using UnityEngine;

namespace Nova.Framework.Services
{
    public sealed class RenderingBootStep : IBootStep
    {
        private readonly NovaRenderProfile _profile;
        private readonly NovaRenderQualityTier _tier;
        private readonly NovaEnvironmentProfile _environment;
        private readonly Camera _world, _ui, _fx;
        private readonly bool _diagnostics;
        private readonly bool _adaptiveRender;
        public RenderingBootStep(NovaRenderProfile profile, NovaRenderQualityTier tier,
            NovaEnvironmentProfile environment, Camera world, Camera ui, Camera fx, bool diagnostics,
            bool adaptiveRender = false)
        {
            _profile = profile;
            _tier = tier;
            _environment = environment;
            _world = world;
            _ui = ui;
            _fx = fx;
            _diagnostics = diagnostics;
            _adaptiveRender = adaptiveRender;
        }

        public string Name => "render.init";
        public BootStage Stage => BootStage.Asset;
        public BootPolicy Policy => BootPolicy.Abort;

        public UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var assets = ctx.Resolve<IAssetService>();
            var scopes = new AssetScopeService(assets);
            ctx.Services.Register<IAssetScopeService>(scopes);
            ctx.Services.Register<ISceneFlowService>(new SceneFlowService(scopes));
            var render = new BuiltinRenderService("Nova.Rendering.Tier");
            ctx.Services.Register<IRenderService>(render);
            if (_profile) render.ApplyProfile(_profile, render.SavedOrDefault(_tier));
            ctx.Services.Register<IAdaptiveRenderService>(new AdaptiveRenderService(render, _adaptiveRender));
            var rig = new CameraRigService(render);
            ctx.Services.Register<ICameraRigService>(rig);
            rig.SetWorldCamera(_world ? _world : Camera.main);
            if (_ui) rig.RegisterCamera(NovaCameraRole.UI, _ui);
            if (_fx) rig.RegisterCamera(NovaCameraRole.FX, _fx);
            ctx.Services.Register(new RenderDiagnosticsService(_diagnostics));
            ctx.Services.Register<IVfxService>(new VfxService(assets));
            ctx.Services.Register<IPostFxService>(new PostFxService(render));
            ctx.Services.Register<IRenderResources>(new RenderResources());
            ctx.Services.Register<IVisibilityService>(new VisibilityService(render));
            var environment = new EnvironmentService();
            ctx.Services.Register<IEnvironmentService>(environment);
            if (_environment) environment.ApplyProfile(_environment, rig.WorldCamera);
            return UniTask.CompletedTask;
        }
    }
}
