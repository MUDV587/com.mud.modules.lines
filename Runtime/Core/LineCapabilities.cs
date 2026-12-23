using System;

namespace MUD.Modules.Lines
{
    [Serializable]
    public struct CapabilityProbeResult
    {
        public bool Supported;
        public LineCapabilityStatus Status;
        public string Reason;

        public static CapabilityProbeResult Ok(string reason = "Supported")
            => new CapabilityProbeResult { Supported = true, Status = LineCapabilityStatus.Supported, Reason = reason };

        public static CapabilityProbeResult Fail(LineCapabilityStatus status, string reason)
            => new CapabilityProbeResult { Supported = false, Status = status, Reason = reason };
    }

    public interface ILinePlatformCapabilities
    {
        CapabilityProbeResult ProbeCompute();
        CapabilityProbeResult ProbeIndirectDraw();
        CapabilityProbeResult ProbeDerivatives();
    }

    public sealed class DefaultLinePlatformCapabilities : ILinePlatformCapabilities
    {
        public CapabilityProbeResult ProbeCompute()
        {
            var supported = UnityEngine.SystemInfo.supportsComputeShaders;
            return supported
                ? CapabilityProbeResult.Ok("Compute shaders supported by SystemInfo.")
                : CapabilityProbeResult.Fail(LineCapabilityStatus.Unsupported, "SystemInfo.supportsComputeShaders is false.");
        }

        public CapabilityProbeResult ProbeIndirectDraw()
        {
            var supported = UnityEngine.SystemInfo.supportsIndirectArgumentsBuffer;
            return supported
                ? CapabilityProbeResult.Ok("Indirect arguments buffer supported.")
                : CapabilityProbeResult.Fail(LineCapabilityStatus.Unsupported, "Indirect arguments buffer unsupported.");
        }

        public CapabilityProbeResult ProbeDerivatives()
        {
            // Most desktop/mobile targets support derivatives in fragment shaders; keep conservative if needed.
            return CapabilityProbeResult.Ok("Assumed supported; verify with shader compilation on target platform.");
        }
    }
}
