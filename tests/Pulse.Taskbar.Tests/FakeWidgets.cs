using System.Runtime.CompilerServices;

// Stand-ins for widgets: each widget's code lives in its own namespace, shared helpers in another.
namespace Pulse.Taskbar.Tests.FakeWidgets.Media
{
    public sealed class FakeMediaView
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Update() => throw new InvalidOperationException("media update failed");
    }
}

namespace Pulse.Taskbar.Tests.FakeWidgets.Sys
{
    using Pulse.Taskbar.Tests.FakeWidgets.Shared;

    public sealed class FakeSystemView
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Draw() => SharedHelper.Fail();
    }
}

namespace Pulse.Taskbar.Tests.FakeWidgets.Shared
{
    public static class SharedHelper
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Fail() => throw new ArgumentException("bad value in a shared control");
    }
}
