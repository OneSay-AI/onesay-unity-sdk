#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace LiveKit
{
    /// <summary>
    /// Compile-time and unit-test signature mirror of upstream io.livekit.livekit-sdk (2.1.1)
    /// used strictly inside OneSay.Sdk.LiveKitTests to verify #if ONESAY_LIVEKIT_UNITY compilation
    /// and runtime behavior offline with -warnaserror.
    /// </summary>
    public class RoomOptions
    {
        public bool AutoSubscribe { get; set; } = true;
    }

    public abstract class YieldInstruction
    {
        private readonly object _gate = new object();
        private bool _isDone;
        private Action? _continuation;

        public bool IsDone
        {
            get
            {
                lock (_gate)
                {
                    return _isDone;
                }
            }
            protected set
            {
                Action? toInvoke = null;
                lock (_gate)
                {
                    _isDone = value;
                    if (_isDone && _continuation is not null)
                    {
                        toInvoke = _continuation;
                        _continuation = null;
                    }
                }
                toInvoke?.Invoke();
            }
        }

        public bool IsError { get; protected set; }

        public YieldInstructionAwaiter GetAwaiter() => new YieldInstructionAwaiter(this);

        internal void RegisterContinuation(Action continuation)
        {
            bool runImmediately = false;
            lock (_gate)
            {
                if (_isDone)
                {
                    runImmediately = true;
                }
                else
                {
                    _continuation += continuation;
                }
            }
            if (runImmediately)
            {
                continuation();
            }
        }

        public readonly struct YieldInstructionAwaiter : INotifyCompletion
        {
            private readonly YieldInstruction _instruction;

            public YieldInstructionAwaiter(YieldInstruction instruction)
            {
                _instruction = instruction;
            }

            public bool IsCompleted => _instruction.IsDone;

            public void OnCompleted(Action continuation)
            {
                _instruction.RegisterContinuation(continuation);
            }

            public void GetResult()
            {
            }
        }
    }

    public sealed class ConnectInstruction : YieldInstruction
    {
        public void Complete(bool isError = false)
        {
            IsError = isError;
            IsDone = true;
        }
    }

    public class Participant
    {
        public Participant(string identity, IReadOnlyDictionary<string, string>? attributes = null)
        {
            Identity = identity;
            Attributes = attributes;
        }

        public string Identity { get; }
        public IReadOnlyDictionary<string, string>? Attributes { get; set; }
    }

    public sealed class LocalParticipant : Participant
    {
        public LocalParticipant(string identity, IReadOnlyDictionary<string, string>? attributes = null)
            : base(identity, attributes)
        {
        }
    }

    /// <summary>
    /// Exact method and delegate signature mirror of upstream io.livekit.livekit-sdk@2.1.1 Room:
    /// - 3-arg Connect(string url, string token, RoomOptions options) (throws NRE if options == null)
    /// - synchronous void Disconnect()
    /// - single-parameter ParticipantDelegate(Participant participant)
    /// - ConnectionDelegate(Room room)
    /// </summary>
    public sealed class Room
    {
        public delegate void ConnectionDelegate(Room room);
        public delegate void ParticipantDelegate(Participant participant);

        public LocalParticipant? LocalParticipant { get; set; }

        public event ConnectionDelegate? Connected;
        public event ConnectionDelegate? Reconnected;
        public event ConnectionDelegate? Reconnecting;
        public event ParticipantDelegate? ParticipantAttributesChanged;

        public string? LastConnectedUrl { get; private set; }
        public string? LastConnectedToken { get; private set; }
        public RoomOptions? LastConnectedOptions { get; private set; }
        public SynchronizationContext? LastConnectSynchronizationContext { get; private set; }
        public int ConnectCallCount { get; private set; }
        public int DisconnectCallCount { get; private set; }
        public bool FailNextConnect { get; set; }
        public bool CompleteConnectSynchronously { get; set; } = true;
        public ConnectInstruction? LastConnectInstruction { get; private set; }

        public int ConnectedHandlerCount => Connected?.GetInvocationList().Length ?? 0;
        public int ReconnectedHandlerCount => Reconnected?.GetInvocationList().Length ?? 0;
        public int ReconnectingHandlerCount => Reconnecting?.GetInvocationList().Length ?? 0;
        public int ParticipantAttributesChangedHandlerCount => ParticipantAttributesChanged?.GetInvocationList().Length ?? 0;

        public ConnectInstruction Connect(string url, string token, RoomOptions options)
        {
            if (options is null)
            {
                throw new NullReferenceException("Upstream LiveKit Room.Connect requires non-null RoomOptions.");
            }
            ConnectCallCount++;
            LastConnectedUrl = url;
            LastConnectedToken = token;
            LastConnectedOptions = options;
            LastConnectSynchronizationContext = SynchronizationContext.Current;
            var op = new ConnectInstruction();
            LastConnectInstruction = op;
            if (CompleteConnectSynchronously)
            {
                op.Complete(FailNextConnect);
            }
            return op;
        }

        public void Disconnect()
        {
            DisconnectCallCount++;
        }

        public void RaiseConnected() => Connected?.Invoke(this);
        public void RaiseReconnected() => Reconnected?.Invoke(this);
        public void RaiseReconnecting() => Reconnecting?.Invoke(this);
        public void RaiseParticipantAttributesChanged(Participant participant) => ParticipantAttributesChanged?.Invoke(participant);
    }
}
