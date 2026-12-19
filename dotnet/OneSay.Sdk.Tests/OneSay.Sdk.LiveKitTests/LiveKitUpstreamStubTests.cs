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

        /// <summary>Mirror of upstream Core/Room.cs RoomOptions field <c>public E2EEOptions E2EE = null;</c>.</summary>
        public E2EEOptions? E2EE = null;
    }

    /// <summary>Mirror of upstream Core/E2EE.cs KeyProviderOptions (public fields).</summary>
    public class KeyProviderOptions
    {
        public byte[]? SharedKey;
        public int RatchetWindowSize;
        public byte[]? RatchetSalt;
        public int FailureTolerance;
    }

    /// <summary>Mirror of upstream Core/E2EE.cs E2EEOptions (its ToProto() returns an empty proto upstream).</summary>
    public class E2EEOptions
    {
        public KeyProviderOptions? KeyProviderOptions;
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

    public sealed class RemoteParticipant : Participant
    {
        public RemoteParticipant(string identity, IReadOnlyDictionary<string, string>? attributes = null)
            : base(identity, attributes)
        {
        }
    }

    public interface IRemoteTrack
    {
    }

    public sealed class RemoteAudioTrackStub : IRemoteTrack
    {
    }

    public class TrackPublication
    {
        public TrackPublication(string sid)
        {
            Sid = sid;
        }

        public string Sid { get; }
    }

    public sealed class RemoteTrackPublication : TrackPublication
    {
        public RemoteTrackPublication(string sid)
            : base(sid)
        {
        }
    }

    /// <summary>
    /// Mirror of upstream Core/E2EE.cs KeyProvider (io.livekit.livekit-sdk 2.1.1):
    /// public void SetKey(string participantIdentity, byte[] key, int keyIndex).
    /// </summary>
    public class KeyProvider
    {
        public List<string> Calls { get; } = new List<string>();
        public List<byte[]> KeyCopies { get; } = new List<byte[]>();
        public bool ThrowUnknownRequestType { get; set; }

        public void SetKey(string participantIdentity, byte[] key, int keyIndex)
        {
            if (ThrowUnknownRequestType)
            {
                // Upstream 2.1.1 sends a bare SetKeyRequest, which FfiRequestExtensions rejects this way.
                throw new Exception("Unknown request type: LiveKit.Proto.SetKeyRequest");
            }
            Calls.Add($"setKey:{participantIdentity}:{keyIndex}");
            KeyCopies.Add((byte[])key.Clone());
        }
    }

    /// <summary>Mirror of upstream Core/E2EE.cs FrameCryptor: public fields and SetKeyIndex(int keyIndex).</summary>
    public class FrameCryptor
    {
        public string ParticipantIdentity;
        public string TrackSid;
        public bool Enabled;
        public int KeyIndex;

        public FrameCryptor(string identity, string trackSid, bool enabled, int keyIndex)
        {
            ParticipantIdentity = identity;
            TrackSid = trackSid;
            Enabled = enabled;
            KeyIndex = keyIndex;
        }

        public List<int> SetKeyIndexCalls { get; } = new List<int>();

        public void SetKeyIndex(int keyIndex)
        {
            KeyIndex = keyIndex;
            SetKeyIndexCalls.Add(keyIndex);
        }
    }

    /// <summary>Mirror of upstream Core/E2EE.cs E2EEManager: public KeyProvider field and List&lt;FrameCryptor&gt; frameCryptors().</summary>
    public class E2EEManager
    {
        public KeyProvider KeyProvider = new KeyProvider();

        public List<FrameCryptor> Cryptors { get; } = new List<FrameCryptor>();

        public List<FrameCryptor> frameCryptors()
        {
            return new List<FrameCryptor>(Cryptors);
        }
    }

    /// <summary>
    /// Exact method and delegate signature mirror of upstream io.livekit.livekit-sdk@2.1.1 Room:
    /// - 3-arg Connect(string url, string token, RoomOptions options) (throws NRE if options == null)
    /// - synchronous void Disconnect()
    /// - single-parameter ParticipantDelegate(Participant participant)
    /// - ConnectionDelegate(Room room)
    /// - DataDelegate(byte[] data, Participant participant, DataPacketKind kind, string topic) (participant null for server-origin data)
    /// - E2EeStateChangedDelegate(Participant participant, EncryptionState state) and event E2EeStateChanged
    /// - SubscribeDelegate(IRemoteTrack, RemoteTrackPublication, RemoteParticipant) and LocalPublishDelegate(TrackPublication, LocalParticipant)
    /// - E2EEManager property (upstream: public get, internal set; created at connect when RoomOptions.E2EE is set)
    /// </summary>
    public sealed class Room
    {
        public delegate void ConnectionDelegate(Room room);
        public delegate void ParticipantDelegate(Participant participant);
        public delegate void DataDelegate(byte[] data, Participant? participant, LiveKit.Proto.DataPacketKind kind, string topic);
        public delegate void E2EeStateChangedDelegate(Participant? participant, LiveKit.Proto.EncryptionState state);
        public delegate void SubscribeDelegate(IRemoteTrack track, RemoteTrackPublication publication, RemoteParticipant participant);
        public delegate void LocalPublishDelegate(TrackPublication publication, LocalParticipant participant);

        public LocalParticipant? LocalParticipant { get; set; }
        public E2EEManager? E2EEManager { get; set; }

        public event ConnectionDelegate? Connected;
        public event ConnectionDelegate? Reconnected;
        public event ConnectionDelegate? Reconnecting;
        public event ConnectionDelegate? Disconnected;
        public event ParticipantDelegate? ParticipantAttributesChanged;
        public event DataDelegate? DataReceived;
        public event E2EeStateChangedDelegate? E2EeStateChanged;
        public event SubscribeDelegate? TrackSubscribed;
        public event LocalPublishDelegate? LocalTrackPublished;

        public int DisconnectedHandlerCount => Disconnected?.GetInvocationList().Length ?? 0;
        public int DataReceivedHandlerCount => DataReceived?.GetInvocationList().Length ?? 0;
        public int E2eeStateChangedHandlerCount => E2EeStateChanged?.GetInvocationList().Length ?? 0;
        public int TrackSubscribedHandlerCount => TrackSubscribed?.GetInvocationList().Length ?? 0;
        public int LocalTrackPublishedHandlerCount => LocalTrackPublished?.GetInvocationList().Length ?? 0;

        public void RaiseDisconnected() => Disconnected?.Invoke(this);
        public void RaiseDataReceived(byte[] data, Participant? participant, LiveKit.Proto.DataPacketKind kind, string topic)
            => DataReceived?.Invoke(data, participant, kind, topic);
        public void RaiseE2eeStateChanged(Participant? participant, LiveKit.Proto.EncryptionState state)
            => E2EeStateChanged?.Invoke(participant, state);
        public void RaiseTrackSubscribed(RemoteParticipant participant)
            => TrackSubscribed?.Invoke(new RemoteAudioTrackStub(), new RemoteTrackPublication("TR_remote"), participant);
        public void RaiseLocalTrackPublished(LocalParticipant participant)
            => LocalTrackPublished?.Invoke(new TrackPublication("TR_local"), participant);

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

namespace LiveKit.Proto
{
    // Upstream protobuf messages that share a name with a LiveKit type, so a `using LiveKit.Proto;` next to
    // `using LiveKit;` stays as ambiguous here as it is against the real package.
    public sealed class FrameCryptor
    {
    }

    public sealed class RoomOptions
    {
    }

    public sealed class KeyProviderOptions
    {
    }

    /// <summary>Mirror of upstream Proto/Room.cs DataPacketKind.</summary>
    public enum DataPacketKind
    {
        KindLossy = 0,
        KindReliable = 1,
    }

    /// <summary>Mirror of upstream Proto/E2Ee.cs EncryptionState.</summary>
    public enum EncryptionState
    {
        New = 0,
        Ok = 1,
        EncryptionFailed = 2,
        DecryptionFailed = 3,
        MissingKey = 4,
        KeyRatcheted = 5,
        InternalError = 6,
    }
}
