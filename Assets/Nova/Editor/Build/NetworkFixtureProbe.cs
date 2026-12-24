using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Network;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>Runs against Tools/NovaNetwork/server.mjs only, with an isolated registry and dummy data.</summary>
    public static class NetworkFixtureProbe
    {
        private const string Endpoint = "127.0.0.1:17777";
        private const uint PrepareId = 100;
        private const uint RenewId = 110;
        private const uint HeartbeatId = 120;
        private const uint WriteId = 200;

        [Serializable]
        private sealed class Request
        {
            public string client;
            public string key;
            public int value;
            public bool dropOnce;
        }

        [Serializable]
        private sealed class Reply
        {
            public string code = "";
            public int value = 0;
            public int revision = 0;
        }

        private sealed class Protocol : INetworkSessionProtocol
        {
            public int Preparations { get; private set; }

            public async UniTask PrepareAsync(IMessageRouter router, CancellationToken ct)
            {
                await Call(router, PrepareId, new Request { client = "local" }, ct);
                Preparations++;
            }

            public async UniTask HeartbeatAsync(IMessageRouter router, CancellationToken ct)
                => await Call(router, HeartbeatId, new Request(), ct);
        }

        private static async UniTask<Reply> Call(IMessageRouter router, uint id, Request body, CancellationToken ct)
        {
            var response = await router.RequestAsync<Request, Reply>(id, body, timeoutSeconds: 12f,
                priority: id == WriteId ? MessagePriority.Normal : MessagePriority.High,
                ct: ct, idempotent: id == WriteId, expectedResponseMessageId: id + 1);
            if (response?.code != "OK")
                throw new InvalidOperationException($"Fixture returned {response?.code} for {id}");
            return response;
        }

        [MenuItem("Nova/AI/Test Local TCP Fixture", false, 201)]
        public static void Run() => VerifyAsync().Forget();

        // Use -batchmode -executeMethod Nova.Editor.Build.NetworkFixtureProbe.RunBatch without -quit.
        public static void RunBatch() => RunBatchAsync().Forget();

        private static async UniTask RunBatchAsync()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch mode required.");
            var exitCode = 1;
            try
            {
                await VerifyAsync();
                exitCode = 0;
            }
            catch (Exception ex) { Debug.LogException(ex); }
            await UniTask.SwitchToMainThread();
            EditorApplication.Exit(exitCode);
        }

        private static async UniTask VerifyAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            using var services = new ServiceRegistry();
            var protocol = new Protocol();
            await new NetworkBootStep(NetworkMode.Tcp, Endpoint, false, protocol)
                .RunAsync(new BootContext(services, new GameLogger()), ct);
            if (!(services.Resolve<IMessageCodec>() is JsonMessageCodec))
                throw new InvalidOperationException("The local TCP fixture requires the JSON codec.");

            var router = services.Resolve<IMessageRouter>();
            var supervisor = services.Resolve<IConnectionSupervisor>();
            await supervisor.StartAsync(Endpoint, ct);
            if (supervisor.State != ConnectionState.Connected)
                throw new InvalidOperationException("Start node Tools/NovaNetwork/server.mjs before testing.");
            await Call(router, RenewId, new Request(), ct);
            await protocol.HeartbeatAsync(router, ct);

            var input = new Request { key = Guid.NewGuid().ToString("N"), value = 42, dropOnce = true };
            var recovered = await Call(router, WriteId, input, ct);
            var duplicate = await Call(router, WriteId, input, ct);
            if (protocol.Preparations < 2 || recovered.value != 42 || recovered.revision < 1 ||
                duplicate.revision != recovered.revision || services.Resolve<IReplayQueue>().Count != 0 ||
                router.PendingCount != 0)
                throw new InvalidOperationException("Reconnect, replay or duplicate response failed.");
            supervisor.Stop();
            Debug.Log($"[Nova TCP] PASS preparations={protocol.Preparations} revision={recovered.revision}");
        }
    }
}
