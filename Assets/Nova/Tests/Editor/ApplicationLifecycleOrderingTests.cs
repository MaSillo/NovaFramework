using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Services;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class ApplicationLifecycleOrderingTests
    {
        private sealed class RecordingApplication : INovaApplication
        {
            private readonly List<string> _calls;
            private readonly IModuleManager _modules;

            public RecordingApplication(List<string> calls, IModuleManager modules)
            {
                _calls = calls;
                _modules = modules;
            }

            public void LoadConfig(IServiceRegistry services) => _calls.Add("application.config");

            public void Register(IServiceRegistry services, Font font)
            {
                _calls.Add("application.register");
                _modules.Register(new DependentModule(_calls));
                _modules.Register(new BaseModule(_calls));
            }

            public void Open(IServiceRegistry services, string startupWindow)
                => _calls.Add("application.open");

            public void Dispose() => _calls.Add("application.dispose");
        }

        private class BaseModule : IGameModule
        {
            private readonly List<string> _calls;

            public BaseModule(List<string> calls) => _calls = calls;
            public virtual string Name => "base";
            public ModuleState State { get; private set; } = ModuleState.Created;

            public virtual UniTask InitializeAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                _calls.Add(Name + ".initialize");
                State = ModuleState.Initialized;
                return UniTask.CompletedTask;
            }

            public virtual UniTask EnterAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                _calls.Add(Name + ".enter");
                State = ModuleState.Entered;
                return UniTask.CompletedTask;
            }

            public void Dispose() => State = ModuleState.Disposed;
        }

        [GameModule("dependent", Depends = new[] { "base" })]
        private sealed class DependentModule : BaseModule
        {
            public DependentModule(List<string> calls) : base(calls) { }
            public override string Name => "dependent";
        }

        [Test]
        public void GameBootstrapPlacesRegisterBeforeModulesAndOpenAfterModules()
        {
            var gameObject = new GameObject("Application lifecycle ordering test");
            try
            {
                gameObject.SetActive(false);
                var bootstrap = gameObject.AddComponent<GameBootstrap>();
                SetPrivateField(bootstrap, "_applicationMode", ApplicationMode.Builtin);

                typeof(GameBootstrap)
                    .GetMethod("BuildPipeline", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(bootstrap, null);

                var pipeline = (BootPipeline)GetPrivateField(bootstrap, "_pipeline");
                var steps = (List<IBootStep>)typeof(BootPipeline)
                    .GetField("_steps", BindingFlags.NonPublic | BindingFlags.Instance)
                    .GetValue(pipeline);
                var names = steps.Select(step => step.Name).ToList();

                var registerIndex = names.IndexOf("application.register");
                var modulesIndex = names.IndexOf("modules.boot");
                var openIndex = names.IndexOf("application.open");

                Assert.That(registerIndex, Is.GreaterThanOrEqualTo(0), string.Join(", ", names));
                Assert.That(modulesIndex, Is.GreaterThan(registerIndex), string.Join(", ", names));
                Assert.That(openIndex, Is.GreaterThan(modulesIndex), string.Join(", ", names));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void ApplicationRegisterInitializesModulesInDependencyOrderBeforeOpen()
        {
            var calls = new List<string>();
            using var services = new ServiceRegistry();
            using var modules = new ModuleManager();
            var app = new RecordingApplication(calls, modules);
            services.Register<INovaApplication>(app);
            services.Register<IModuleManager>(modules);

            var pipeline = new BootPipeline()
                .Add(new BusinessBootStep("application.register", context =>
                    context.Resolve<INovaApplication>().Register(context.Services, null), BootPolicy.Abort))
                .Add(new ModuleBootStep())
                .Add(new BusinessBootStep("application.open", context =>
                    context.Resolve<INovaApplication>().Open(context.Services, "home"), BootPolicy.Abort));

            var result = pipeline.RunAsync(new BootContext(services, new GameLogger())).GetAwaiter().GetResult();

            Assert.That(result.Success, Is.True, result.Report());
            CollectionAssert.AreEqual(new[]
            {
                "application.register",
                "base.initialize",
                "dependent.initialize",
                "base.enter",
                "dependent.enter",
                "application.open",
            }, calls);
            Assert.That(modules.StateOf("base"), Is.EqualTo(ModuleState.Entered));
            Assert.That(modules.StateOf("dependent"), Is.EqualTo(ModuleState.Entered));
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void CancellationCannotReportSuccessfulStartup(bool beforeBoot, bool lastStep)
        {
            using var services = new ServiceRegistry();
            using var cts = new CancellationTokenSource();
            var calls = new List<string>();
            var pipeline = new BootPipeline().Add(new BusinessBootStep("cancel", _ =>
            {
                calls.Add("cancel");
                cts.Cancel();
            }));
            if (!lastStep) pipeline.Add(new BusinessBootStep("open", _ => calls.Add("open")));
            if (beforeBoot) cts.Cancel();
            var context = new BootContext(services, new GameLogger());
            Assert.Catch<OperationCanceledException>(() => pipeline.RunAsync(context, cts.Token).GetAwaiter().GetResult());
            CollectionAssert.AreEqual(beforeBoot ? Array.Empty<string>() : new[] { "cancel" }, calls);
        }

        [Test]
        public void AbortedRegistrationSkipsOpenAndFreshServicesCanBoot()
        {
            var attempts = 0;
            var opens = 0;
            var pipeline = new BootPipeline()
                .Add(new BusinessBootStep("register", _ =>
                {
                    if (++attempts == 1) throw new InvalidOperationException("Registration failed");
                }, BootPolicy.Abort))
                .Add(new BusinessBootStep("open", _ => opens++, BootPolicy.Abort));
            BootResult Start()
            {
                using var services = new ServiceRegistry();
                return pipeline.RunAsync(new BootContext(services, new GameLogger())).GetAwaiter().GetResult();
            }

            var first = Start();
            Assert.That(first.Success, Is.False);
            Assert.That(first.Steps[1].Error, Is.EqualTo("skipped"));
            Assert.That(opens, Is.Zero);
            Assert.That(Start().Success, Is.True);
            Assert.That(opens, Is.EqualTo(1));
        }

        private static object GetPrivateField(object target, string fieldName)
            => target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

        private static void SetPrivateField(object target, string fieldName, object value)
            => target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    }
}
