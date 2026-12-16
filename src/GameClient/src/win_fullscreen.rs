use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Dwm::{DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_DONOTROUND, DWMWCP_ROUND, DwmSetWindowAttribute};
use windows_sys::Win32::Graphics::Gdi::{GetMonitorInfoW, MONITOR_DEFAULTTONEAREST, MONITORINFO, MonitorFromWindow};
use windows_sys::Win32::UI::Shell::{DefSubclassProc, SetWindowSubclass};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    HWND_TOP, SC_MOVE, SC_SIZE, SWP_FRAMECHANGED, SWP_NOOWNERZORDER, SetWindowPos, WINDOWPOS, WM_SYSCOMMAND, WM_WINDOWPOSCHANGING,
};

static ACTIVE: AtomicBool = AtomicBool::new(false);
static HOOKED: AtomicIsize = AtomicIsize::new(0);

fn monitor_rect(hwnd: HWND) -> Option<RECT> {
    unsafe {
        let monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        let mut info: MONITORINFO = std::mem::zeroed();
        info.cbSize = std::mem::size_of::<MONITORINFO>() as u32;
        (GetMonitorInfoW(monitor, &mut info) != 0).then_some(info.rcMonitor)
    }
}

unsafe extern "system" fn subclass(hwnd: HWND, message: u32, wparam: WPARAM, lparam: LPARAM, _: usize, _: usize) -> LRESULT {
    if ACTIVE.load(Ordering::Relaxed) {
        if message == WM_SYSCOMMAND && matches!((wparam & 0xFFF0) as u32, SC_MOVE | SC_SIZE) {
            return 0;
        }
        if message == WM_WINDOWPOSCHANGING && lparam != 0 {
            if let Some(rect) = monitor_rect(hwnd) {
                let position = unsafe { &mut *(lparam as *mut WINDOWPOS) };
                position.x = rect.left;
                position.y = rect.top;
                position.cx = rect.right - rect.left;
                position.cy = rect.bottom - rect.top;
            }
        }
    }
    unsafe { DefSubclassProc(hwnd, message, wparam, lparam) }
}

pub fn apply(hwnd: isize, fullscreen: bool) {
    let window = hwnd as HWND;
    unsafe {
        if HOOKED.swap(hwnd, Ordering::Relaxed) != hwnd {
            SetWindowSubclass(window, Some(subclass), 1, 0);
        }
        ACTIVE.store(fullscreen, Ordering::Relaxed);
        let corner = if fullscreen { DWMWCP_DONOTROUND } else { DWMWCP_ROUND };
        DwmSetWindowAttribute(window, DWMWA_WINDOW_CORNER_PREFERENCE as u32, &corner as *const _ as *const _, 4);
        if fullscreen {
            if let Some(rect) = monitor_rect(window) {
                SetWindowPos(window, HWND_TOP, rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top, SWP_FRAMECHANGED | SWP_NOOWNERZORDER);
            }
        }
    }
}
