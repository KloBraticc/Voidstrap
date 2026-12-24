use crate::error::{Code, Coded, Error, Result};
use crate::media::Size;
use std::time::{Duration, Instant};
use windows::core::Interface;
use windows::Win32::Devices::Display::*;
use windows::Win32::Foundation::{HWND, LUID, RECT};
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::Graphics::Gdi::*;

const RETRY: Duration = Duration::from_millis(500);
const RECHECK: Duration = Duration::from_secs(1);

#[derive(Clone)]
pub struct Gpu {
    pub device: ID3D11Device,
    pub context: ID3D11DeviceContext,
    pub vendor: u32,
    luid: LUID,
}

pub struct Picture {
    pub view: ID3D11ShaderResourceView,
    pub size: Size,
    pub rotation: DXGI_MODE_ROTATION,
    pub gain: f32,
    pub texture: ID3D11Texture2D,
    desc: D3D11_TEXTURE2D_DESC,
}

enum Source {
    Lost(Instant),
    Duplication(IDXGIOutputDuplication, f32),
    Desktop(Desktop),
}

pub struct Screen {
    pub gpu: Gpu,
    pub picture: Option<Picture>,
    pub size: Size,
    monitor: HMONITOR,
    checked: Instant,
    source: Source,
}

impl Screen {
    pub fn open(window: i64) -> Result<Self> {
        let monitor = nearest(window);
        let gpu = match locate(monitor)? {
            Some((adapter, _)) => Gpu::new(Some(&adapter))?,
            None => Gpu::new(None)?,
        };
        let now = Instant::now();
        let mut screen = Screen { gpu, picture: None, size: (0, 0), monitor, checked: now, source: Source::Lost(now) };
        screen.connect()?;
        Ok(screen)
    }

    pub fn refresh(&mut self, window: i64) -> Result<()> {
        let now = Instant::now();
        if now - self.checked >= RECHECK {
            self.checked = now;
            let monitor = nearest(window);
            if monitor != self.monitor || matches!(&self.source, Source::Desktop(desktop) if area(monitor) != Some(desktop.area)) {
                self.monitor = monitor;
                self.source = Source::Lost(now);
            }
        }
        match &mut self.source {
            Source::Lost(retry) if now < *retry => Ok(()),
            Source::Lost(_) => self.connect(),
            Source::Desktop(desktop) => {
                let (pixels, desc) = desktop.grab()?;
                let picture = Picture::fit(&mut self.picture, &self.gpu, &desc, DXGI_MODE_ROTATION_IDENTITY, 0.0)?;
                unsafe { self.gpu.context.UpdateSubresource(&picture.texture, 0, None, pixels as _, desc.Width * 4, 0) };
                Ok(())
            }
            Source::Duplication(duplication, gain) => {
                let mut info = DXGI_OUTDUPL_FRAME_INFO::default();
                let mut frame = None;
                match unsafe { duplication.AcquireNextFrame(0, &mut info, &mut frame) } {
                    Ok(()) => {}
                    Err(error) if error.code() == DXGI_ERROR_WAIT_TIMEOUT => return Ok(()),
                    Err(_) => {
                        self.source = Source::Lost(now);
                        return self.gpu.check();
                    }
                }
                let copied = match frame {
                    Some(frame) if info.LastPresentTime != 0 || self.picture.is_none() => unsafe {
                        let texture: ID3D11Texture2D = frame.cast()?;
                        let mut desc = D3D11_TEXTURE2D_DESC::default();
                        texture.GetDesc(&mut desc);
                        let rotation = duplication.GetDesc().Rotation;
                        Picture::fit(&mut self.picture, &self.gpu, &desc, rotation, *gain).map(|picture| self.gpu.context.CopyResource(&picture.texture, &texture))
                    },
                    _ => Ok(()),
                };
                let _ = unsafe { duplication.ReleaseFrame() };
                copied
            }
        }
    }

    fn connect(&mut self) -> Result<()> {
        self.gpu.check()?;
        let area = area(self.monitor);
        let found = locate(self.monitor)?;
        if let Some((adapter, output)) = &found {
            if unsafe { adapter.GetDesc1()? }.AdapterLuid != self.gpu.luid {
                return Err(Error::new(Code::NoCapture, "the display moved to another graphics card"));
            }
            match duplicate(&self.gpu.device, output) {
                Ok((duplication, gain)) => self.source = Source::Duplication(duplication, gain),
                Err(error) if ![DXGI_ERROR_UNSUPPORTED, DXGI_ERROR_NOT_CURRENTLY_AVAILABLE].contains(&error.code()) => {
                    self.source = Source::Lost(Instant::now() + RETRY);
                    if self.size.0 == 0 {
                        self.size = area.map_or((0, 0), size);
                    }
                    return Ok(());
                }
                Err(_) => {}
            }
        }
        let area = area.ok_or_else(|| Error::new(Code::NoCapture, "no display is connected"))?;
        if !matches!(self.source, Source::Duplication(..)) {
            self.source = Source::Desktop(Desktop::open(area)?);
        }
        self.size = size(area);
        Ok(())
    }
}

impl Gpu {
    pub fn new(adapter: Option<&IDXGIAdapter1>) -> Result<Self> {
        let kind = if adapter.is_some() { D3D_DRIVER_TYPE_UNKNOWN } else { D3D_DRIVER_TYPE_WARP };
        let desc = adapter.map(|adapter| unsafe { adapter.GetDesc1() }).transpose()?.unwrap_or_default();
        let adapter = adapter.map(|adapter| adapter.cast::<IDXGIAdapter>()).transpose()?;
        let create = |flags| unsafe {
            let mut device = None;
            let mut context = None;
            D3D11CreateDevice(adapter.as_ref(), kind, Default::default(), flags, None, D3D11_SDK_VERSION, Some(&mut device), None, Some(&mut context))?;
            Ok::<_, windows::core::Error>(device.zip(context))
        };
        let created = create(D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT).or_else(|_| create(D3D11_CREATE_DEVICE_BGRA_SUPPORT));
        let (device, context) = created.code(Code::NoCapture)?.ok_or_else(|| Error::new(Code::NoCapture, "no graphics device"))?;
        unsafe {
            let _ = device.cast::<ID3D11Multithread>()?.SetMultithreadProtected(true);
            let _ = device.cast::<IDXGIDevice>()?.SetGPUThreadPriority(7);
        }
        Ok(Gpu { device, context, vendor: desc.VendorId, luid: desc.AdapterLuid })
    }

    fn check(&self) -> Result<()> {
        unsafe { self.device.GetDeviceRemovedReason() }.code(Code::NoCapture)
    }

    pub fn texture(&self, desc: &D3D11_TEXTURE2D_DESC) -> Result<ID3D11Texture2D> {
        let mut texture = None;
        unsafe { self.device.CreateTexture2D(desc, None, Some(&mut texture))? };
        texture.ok_or_else(|| Error::new(Code::NoCapture, "no texture"))
    }
}

impl Picture {
    pub fn fit<'a>(slot: &'a mut Option<Self>, gpu: &Gpu, wanted: &D3D11_TEXTURE2D_DESC, rotation: DXGI_MODE_ROTATION, gain: f32) -> Result<&'a Self> {
        let same = |picture: &Picture| {
            let desc = &picture.desc;
            (desc.Width, desc.Height, desc.Format, picture.rotation, picture.gain) == (wanted.Width, wanted.Height, wanted.Format, rotation, gain)
        };
        if !slot.as_ref().is_some_and(same) {
            let desc = surface(wanted.Width, wanted.Height, wanted.Format, D3D11_BIND_SHADER_RESOURCE);
            let texture = gpu.texture(&desc)?;
            let mut view = None;
            unsafe { gpu.device.CreateShaderResourceView(&texture, None, Some(&mut view))? };
            let view = view.ok_or_else(|| Error::new(Code::NoCapture, "no texture view"))?;
            let turned = matches!(rotation, DXGI_MODE_ROTATION_ROTATE90 | DXGI_MODE_ROTATION_ROTATE270);
            let size = if turned { (desc.Height, desc.Width) } else { (desc.Width, desc.Height) };
            *slot = Some(Picture { view, size, rotation, gain, texture, desc });
        }
        slot.as_ref().ok_or_else(|| Error::new(Code::NoCapture, "no picture"))
    }
}

pub fn surface(width: u32, height: u32, format: DXGI_FORMAT, bind: D3D11_BIND_FLAG) -> D3D11_TEXTURE2D_DESC {
    D3D11_TEXTURE2D_DESC {
        Width: width,
        Height: height,
        MipLevels: 1,
        ArraySize: 1,
        Format: format,
        SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
        Usage: D3D11_USAGE_DEFAULT,
        BindFlags: bind.0 as u32,
        ..Default::default()
    }
}

fn nearest(window: i64) -> HMONITOR {
    unsafe { MonitorFromWindow(HWND(window as _), MONITOR_DEFAULTTOPRIMARY) }
}

fn area(monitor: HMONITOR) -> Option<RECT> {
    let mut info = MONITORINFO { cbSize: size_of::<MONITORINFO>() as u32, ..Default::default() };
    unsafe { GetMonitorInfoW(monitor, &mut info) }.as_bool().then_some(info.rcMonitor)
}

fn size(area: RECT) -> Size {
    ((area.right - area.left) as u32, (area.bottom - area.top) as u32)
}

fn locate(monitor: HMONITOR) -> Result<Option<(IDXGIAdapter1, IDXGIOutput)>> {
    unsafe {
        let factory: IDXGIFactory1 = CreateDXGIFactory1().code(Code::NoCapture)?;
        for adapter in (0..).map_while(|index| factory.EnumAdapters1(index).ok()) {
            for output in (0..).map_while(|index| adapter.EnumOutputs(index).ok()) {
                if output.GetDesc()?.Monitor == monitor {
                    return Ok(Some((adapter, output)));
                }
            }
        }
        Ok(None)
    }
}

fn duplicate(device: &ID3D11Device, output: &IDXGIOutput) -> windows::core::Result<(IDXGIOutputDuplication, f32)> {
    unsafe {
        if let Ok(output) = output.cast::<IDXGIOutput6>() {
            let desc = output.GetDesc1()?;
            if desc.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 {
                if let Ok(duplication) = output.DuplicateOutput1(device, 0, &[DXGI_FORMAT_R16G16B16A16_FLOAT]) {
                    return Ok((duplication, 1.0 / white_level(&desc.DeviceName).unwrap_or(2.5)));
                }
            }
        }
        Ok((output.cast::<IDXGIOutput1>()?.DuplicateOutput(device)?, 0.0))
    }
}

fn white_level(device: &[u16; 32]) -> Option<f32> {
    unsafe {
        let (mut paths, mut modes) = (0, 0);
        GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &mut paths, &mut modes).ok().ok()?;
        let mut path = vec![DISPLAYCONFIG_PATH_INFO::default(); paths as usize];
        let mut mode = vec![DISPLAYCONFIG_MODE_INFO::default(); modes as usize];
        QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &mut paths, path.as_mut_ptr(), &mut modes, mode.as_mut_ptr(), None).ok().ok()?;
        path.iter().take(paths as usize).find_map(|path| {
            let mut source = DISPLAYCONFIG_SOURCE_DEVICE_NAME::default();
            source.header.r#type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
            source.header.size = size_of_val(&source) as u32;
            source.header.adapterId = path.sourceInfo.adapterId;
            source.header.id = path.sourceInfo.id;
            if DisplayConfigGetDeviceInfo(&mut source.header) != 0 || source.viewGdiDeviceName != *device {
                return None;
            }
            let mut white = DISPLAYCONFIG_SDR_WHITE_LEVEL::default();
            white.header.r#type = DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL;
            white.header.size = size_of_val(&white) as u32;
            white.header.adapterId = path.targetInfo.adapterId;
            white.header.id = path.targetInfo.id;
            (DisplayConfigGetDeviceInfo(&mut white.header) == 0 && white.SDRWhiteLevel > 0).then(|| white.SDRWhiteLevel as f32 / 1000.0)
        })
    }
}

struct Desktop {
    area: RECT,
    screen: HDC,
    memory: HDC,
    bitmap: HBITMAP,
    pixels: *mut std::ffi::c_void,
}

impl Desktop {
    fn open(area: RECT) -> Result<Self> {
        let (width, height) = size(area);
        let header = BITMAPINFOHEADER {
            biSize: size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: width as i32,
            biHeight: -(height as i32),
            biPlanes: 1,
            biBitCount: 32,
            ..Default::default()
        };
        unsafe {
            let screen = GetDC(None);
            let memory = CreateCompatibleDC(Some(screen));
            let mut desktop = Desktop { area, screen, memory, bitmap: HBITMAP::default(), pixels: std::ptr::null_mut() };
            let info = BITMAPINFO { bmiHeader: header, ..Default::default() };
            desktop.bitmap = CreateDIBSection(Some(memory), &info, DIB_RGB_COLORS, &mut desktop.pixels, None, 0).code(Code::NoCapture)?;
            SelectObject(memory, desktop.bitmap.into());
            Ok(desktop)
        }
    }

    fn grab(&self) -> Result<(*mut std::ffi::c_void, D3D11_TEXTURE2D_DESC)> {
        let (width, height) = size(self.area);
        let _ = unsafe { BitBlt(self.memory, 0, 0, width as i32, height as i32, Some(self.screen), self.area.left, self.area.top, SRCCOPY) };
        Ok((self.pixels, surface(width, height, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_SHADER_RESOURCE)))
    }
}

impl Drop for Desktop {
    fn drop(&mut self) {
        unsafe {
            let _ = DeleteDC(self.memory);
            let _ = DeleteObject(self.bitmap.into());
            ReleaseDC(None, self.screen);
        }
    }
}
