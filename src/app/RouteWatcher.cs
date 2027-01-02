using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace AntigravityGeminiDns {
 // Event-driven Windows routing-table change subscription (iphlpapi!NotifyRouteChange2)
 // with bounded burst coalescing. Catches Wi-Fi/Ethernet default-route metric switches,
 // VPN/TUN route takeovers, and cellular transitions even when interface IPs do not change.
 internal sealed class RouteWatcher : IDisposable {
  const ushort AfUnspec = 0;

  [UnmanagedFunctionPointer(CallingConvention.StdCall)]
  delegate void RouteChangeCallback(IntPtr callerContext, IntPtr row, int notificationType);

  [DllImport("iphlpapi.dll")]
  static extern uint NotifyRouteChange2(ushort addressFamily, RouteChangeCallback callback, IntPtr callerContext, [MarshalAs(UnmanagedType.Bool)] bool initialNotification, out IntPtr notificationHandle);

  [DllImport("iphlpapi.dll")]
  static extern uint CancelMibChangeNotify2(IntPtr notificationHandle);

  readonly object gate = new object();
  readonly Action onRouteSettled;
  readonly int quietMs;
  readonly int maxWaitMs;
  readonly Timer debounceTimer;
  RouteChangeCallback pinnedCallback;
  IntPtr notificationHandle;
  long firstBurstTick;
  bool burstPending;
  bool disposed;

  internal bool Subscribed { get; private set; }

  internal RouteWatcher(Action onRouteSettled, int quietMs = 1200, int maxWaitMs = 4000, bool subscribeOs = true) {
   this.onRouteSettled = onRouteSettled ?? throw new ArgumentNullException(nameof(onRouteSettled));
   this.quietMs = Math.Max(50, quietMs);
   this.maxWaitMs = Math.Max(this.quietMs, maxWaitMs);
   debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
   if (subscribeOs) TrySubscribe();
  }

  void TrySubscribe() {
   try {
    pinnedCallback = OnNativeRouteChanged;
    uint rc = NotifyRouteChange2(AfUnspec, pinnedCallback, IntPtr.Zero, false, out IntPtr handle);
    if (rc == 0 && handle != IntPtr.Zero) {
     notificationHandle = handle;
     Subscribed = true;
    } else {
     pinnedCallback = null;
    }
   } catch {
    pinnedCallback = null;
    notificationHandle = IntPtr.Zero;
   }
  }

  void OnNativeRouteChanged(IntPtr callerContext, IntPtr row, int notificationType) {
   SignalChange();
  }

  // Coalesces bursts of multi-route notifications into a single trailing callback bounded by maxWaitMs.
  internal void SignalChange() {
   lock (gate) {
    if (disposed) return;
    long now = Environment.TickCount64;
    if (!burstPending) {
     burstPending = true;
     firstBurstTick = now;
    }
    long elapsed = Math.Max(0L, now - firstBurstTick);
    int remainingCap = (int)Math.Max(0L, maxWaitMs - elapsed);
    int delay = Math.Min(quietMs, remainingCap);
    try { debounceTimer.Change(delay, Timeout.Infinite); } catch (ObjectDisposedException) { }
   }
  }

  void OnDebounceElapsed(object state) {
   lock (gate) {
    if (disposed || !burstPending) return;
    burstPending = false;
    firstBurstTick = 0;
   }
   try { onRouteSettled(); } catch { }
  }

  public void Dispose() {
   IntPtr handleToCancel;
   lock (gate) {
    if (disposed) return;
    disposed = true;
    burstPending = false;
    handleToCancel = notificationHandle;
    notificationHandle = IntPtr.Zero;
    Subscribed = false;
   }
   try { debounceTimer.Dispose(); } catch { }
   if (handleToCancel != IntPtr.Zero) {
    uint rc = 1;
    try { rc = CancelMibChangeNotify2(handleToCancel); } catch { }
    // Release the callback delegate only once the OS confirms unregistration;
    // otherwise keep it rooted so a late kernel callback cannot invoke collected memory.
    if (rc == 0) pinnedCallback = null;
   } else {
    pinnedCallback = null;
   }
  }
 }
}
