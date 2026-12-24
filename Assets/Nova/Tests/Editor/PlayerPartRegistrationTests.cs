using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Data;
using Nova.Framework.Events;
using Nova.Framework.Services;
using NUnit.Framework;

namespace Nova.Framework.Tests
{
    public sealed class PlayerPartRegistrationTests
    {
        [Part("project")]
        private sealed class ProjectPart : PartDataBase
        {
            public int Loads { get; private set; }
            public int Clears { get; private set; }

            protected override UniTask OnLoadAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Loads++;
                return UniTask.CompletedTask;
            }

            protected override void OnClear() => Clears++;
        }

        private sealed class ProjectModule : IGameModule
        {
            private readonly IPlayerStore _store;
            public ProjectModule(IPlayerStore store) => _store = store;
            public string Name => "project";
            public ModuleState State { get; private set; }
            public ProjectPart Part { get; private set; }

            public async UniTask InitializeAsync(CancellationToken ct)
            {
                Part = await _store.LoadAsync<ProjectPart>(ct);
                State = ModuleState.Initialized;
            }

            public UniTask EnterAsync(CancellationToken ct)
            {
                if (!Part.IsLoaded) throw new InvalidOperationException("Part is not loaded.");
                State = ModuleState.Entered;
                return UniTask.CompletedTask;
            }

            public void Dispose() => State = ModuleState.Disposed;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ModuleLoadsPartRegisteredAfterDataBoot(bool loadAll)
        {
            using var services = new ServiceRegistry();
            services.Register<IEventBus>(new EventBus());
            services.Register<ISaveStore>(new LocalSaveStore("Library/Nova/PlayerPartRegistrationTests"));
            services.Register<IModuleManager>(new ModuleManager());
            ProjectModule module = null;
            var pipeline = new BootPipeline()
                .Add(new DataBootStep(loadAll))
                .Add(new BusinessBootStep("application.register", ctx =>
                {
                    ctx.Resolve<IPlayerPartRegistry>().Register<ProjectPart>();
                    module = new ProjectModule(ctx.Resolve<IPlayerStore>());
                    ctx.Resolve<IModuleManager>().Register(module);
                }, BootPolicy.Abort))
                .Add(new ModuleBootStep());

            var result = pipeline.RunAsync(new BootContext(services, new GameLogger())).GetAwaiter().GetResult();
            Assert.That(result.Success, Is.True, result.Report());
            Assert.That(result.FirstFailure, Is.Null, result.Report());
            Assert.That(module.State, Is.EqualTo(ModuleState.Entered));
            Assert.That(module.Part, Is.SameAs(services.Resolve<IPlayerStore>().Part<ProjectPart>()));
            Assert.That(module.Part.PartKey, Is.EqualTo("project"));
            Assert.That(module.Part.Loads, Is.EqualTo(1));
            services.DisposeAll();
            Assert.That(module.Part.Clears, Is.EqualTo(1));
            Assert.That(module.State, Is.EqualTo(ModuleState.Disposed));
        }

        [Test]
        public void RegistryPreservesExplicitInstanceAndRejectsRegistrationAfterShutdown()
        {
            using var services = new ServiceRegistry();
            services.Register<IEventBus>(new EventBus());
            services.Register<ISaveStore>(new LocalSaveStore("Library/Nova/PlayerPartRegistrationTests"));
            new DataBootStep(false).RunAsync(new BootContext(services, new GameLogger()), default)
                .GetAwaiter().GetResult();
            var registry = services.Resolve<IPlayerPartRegistry>();
            var part = new ProjectPart();
            registry.Register(part);
            Assert.That(services.Resolve<IPlayerStore>().Part<ProjectPart>(), Is.SameAs(part));
            Assert.That(part.IsLoaded, Is.False);
            services.DisposeAll();
            Assert.Throws<ObjectDisposedException>(() => registry.Register(new ProjectPart()));
        }
    }
}
