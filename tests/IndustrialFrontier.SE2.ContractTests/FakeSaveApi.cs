// Original test doubles for exception/control flow, NOT retail ABI or save semantics.
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.Replication;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Filesystem.StorageManagers;

namespace Keen.Game2.Simulation.Replication { public interface IGameServer { } }
namespace Keen.Game2.Simulation.RuntimeSystems.Saves
{
    public static class SaveSessionComponent
    {
        public interface ISaveShortcut
        {
            Keen.VRage.Library.Threading.Task<SaveResults> SaveGameImplementation(string? name);
            Keen.VRage.Library.Threading.Task<bool> DoesSaveExistImplementation(ContainerId id);
        }
    }
}
namespace Keen.VRage.Library.Filesystem.StorageManagers
{
    public sealed record ContainerId(string Name);
    public enum SaveResults { Success, FailureSaveInProgress, Failure }
}
namespace Keen.VRage.Core.Game.Systems
{
    public static class FakeSaveServices
    {
        private sealed class Holder
        {
            public object? Service;
            public Dictionary<Type, object> Additional { get; } = [];
        }
        private static readonly ConditionalWeakTable<Session, Holder> Services = new();
        public static void SetSaveService(this Session session, IGameServer service) => Services.GetValue(session, _ => new Holder()).Service = service;
        public static void SetService<T>(this Session session, T service) where T : class =>
            Services.GetValue(session, _ => new Holder()).Additional[typeof(T)] = service;
        internal static T? FindService<T>(Session session) where T : class
        {
            var holder = Services.GetValue(session, _ => new Holder());
            return holder.Service as T ?? holder.Additional.GetValueOrDefault(typeof(T)) as T;
        }
    }
}
namespace Keen.VRage.Core.Game.Components
{
    public static class FakeGameEntityExtensions
    {
        public static T? TryGet<T>(this Session session) where T : class => FakeSaveServices.FindService<T>(session);
    }
}
namespace Keen.VRage.Library.Threading
{
    public sealed class Task<T>
    {
        public FakeAwaiter Awaiter { get; } = new();
        public bool ThrowGetAwaiter { get; set; }
        public FakeAwaiter GetAwaiter() => ThrowGetAwaiter ? throw new IOException("fake getter") : Awaiter;
        public static Task<T> FromResult(T result)
        {
            var task = new Task<T>(); task.Awaiter.Value = result; task.Awaiter.Completed = true; return task;
        }
        public sealed class FakeAwaiter : System.Runtime.CompilerServices.INotifyCompletion
        {
            public T Value = default!;
            public bool Completed;
            public bool ThrowCompleted;
            public bool ThrowRegistration;
            public bool ThrowResult;
            public Action? Continuation;
            public bool IsCompleted => ThrowCompleted ? throw new IOException("fake status") : Completed;
            public T GetResult() => ThrowResult ? throw new IOException("fake result") : Value;
            public void OnCompleted(Action continuation)
            {
                if (ThrowRegistration) throw new IOException("fake registration");
                Continuation = continuation;
            }
            public void Complete(T result) { Value = result; Completed = true; Continuation?.Invoke(); }
        }
    }
}
