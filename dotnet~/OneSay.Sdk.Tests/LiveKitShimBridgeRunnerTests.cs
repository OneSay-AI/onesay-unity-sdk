#nullable enable

extern alias LiveKitVerified;

using System.Threading.Tasks;

namespace OneSay.Sdk.Tests
{
    internal static class LiveKitShimBridgeRunnerTests
    {
        public static void Register(TestSuiteRunner runner)
        {
            runner.AddAsync(
                "LiveKitUnity.ConnectAsync3ArgNonNullOptionsSyncContextAndError",
                LiveKitVerified::OneSay.Sdk.LiveKitTests.LiveKitBridgeVerificationTests.RunConnectAsyncSyncContextAndErrorVerificationAsync);
            runner.AddAsync(
                "LiveKitUnity.ConsentBridgeSymmetricConnectedReconnectedAttributesAndZeroReconnecting",
                LiveKitVerified::OneSay.Sdk.LiveKitTests.LiveKitBridgeVerificationTests.RunConsentBridgeSymmetricEventsVerificationAsync);
            runner.AddAsync(
                "LiveKitUnity.VoiceAgentControllerJoinConsentSyncDisconnectAndClearSecrets",
                LiveKitVerified::OneSay.Sdk.LiveKitTests.LiveKitBridgeVerificationTests.RunVoiceAgentControllerVerificationAsync);
            runner.AddAsync(
                "LiveKitUnity.MediaKeySinkSetKeyFrameCryptorAndRoomEventBridge",
                LiveKitVerified::OneSay.Sdk.LiveKitTests.LiveKitMediaKeyVerificationTests.RunMediaKeyBridgeVerificationAsync);
            runner.AddAsync(
                "LiveKitUnity.E2eeDefaultSinkRefusesWithoutUpstreamCalls",
                LiveKitVerified::OneSay.Sdk.LiveKitTests.LiveKitMediaKeyVerificationTests.RunDefaultSinkRefusesWithoutUpstreamCallsAsync);
            runner.AddAsync(
                "LiveKitUnity.E2eeJoinRefusedBeforeConnect",
                LiveKitVerified::OneSay.Sdk.LiveKitTests.LiveKitBridgeVerificationTests.RunE2eeJoinRefusedBeforeConnectAsync);
        }
    }
}
