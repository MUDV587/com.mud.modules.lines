using System.Runtime.InteropServices;
using NUnit.Framework;

namespace MUD.Modules.Lines.Tests.Editor
{
    public class LineLayoutTests
    {
        // Must match the GpuStyle struct in the line HLSL shaders (24 floats = 96 bytes).
        [Test]
        public void GpuLineStyle_Stride_Is96Bytes()
        {
            Assert.AreEqual(96, GpuLineStyle.Stride);
            Assert.AreEqual(96, Marshal.SizeOf<GpuLineStyle>());
        }
    }
}
