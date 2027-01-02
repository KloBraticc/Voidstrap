use crate::error::{Error, Result};
use windows::core::Interface;
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::IDXGIDevice;

pub type View = ID3D11ShaderResourceView;
pub type Target = ID3D11RenderTargetView;

const INPUTS: usize = 4;
const OUTPUTS: usize = 2;

pub struct Image {
    pub width: u32,
    pub height: u32,
    pub read: View,
    pub target: Target,
}

impl Image {
    pub fn size(&self) -> [f32; 4] {
        size(self.width, self.height)
    }
}

pub fn size(width: u32, height: u32) -> [f32; 4] {
    [width as f32, height as f32, 1.0 / width as f32, 1.0 / height as f32]
}

pub fn made<T>(resource: Option<T>) -> Result<T> {
    resource.ok_or_else(|| Error::new("the graphics card refused a resource"))
}

pub struct Gpu {
    pub device: ID3D11Device,
    pub context: ID3D11DeviceContext,
    corner: ID3D11VertexShader,
    samplers: [Option<ID3D11SamplerState>; 2],
    constants: ID3D11Buffer,
}

impl Gpu {
    pub fn new(device: ID3D11Device, context: ID3D11DeviceContext, corner: &[u8], constants: u32) -> Result<Self> {
        let sampler = |filter| -> Result<Option<ID3D11SamplerState>> {
            let desc = D3D11_SAMPLER_DESC {
                Filter: filter,
                AddressU: D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV: D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW: D3D11_TEXTURE_ADDRESS_CLAMP,
                ComparisonFunc: D3D11_COMPARISON_NEVER,
                MaxLOD: f32::MAX,
                ..Default::default()
            };
            let mut state = None;
            unsafe { device.CreateSamplerState(&desc, Some(&mut state))? };
            Ok(Some(made(state)?))
        };
        let samplers = [sampler(D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT)?, sampler(D3D11_FILTER_MIN_MAG_MIP_POINT)?];
        let (mut vertex, mut buffer) = (None, None);
        let desc = D3D11_BUFFER_DESC { ByteWidth: constants, BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32, ..Default::default() };
        unsafe {
            device.CreateVertexShader(corner, None, Some(&mut vertex))?;
            device.CreateBuffer(&desc, None, Some(&mut buffer))?;
        }
        Ok(Gpu { corner: made(vertex)?, samplers, constants: made(buffer)?, device, context })
    }

    pub fn shader(&self, code: &[u8]) -> Result<ID3D11PixelShader> {
        let mut shader = None;
        unsafe { self.device.CreatePixelShader(code, None, Some(&mut shader))? };
        made(shader)
    }

    pub fn image(&self, width: u32, height: u32, format: DXGI_FORMAT) -> Result<Image> {
        let desc = D3D11_TEXTURE2D_DESC {
            Width: width,
            Height: height,
            MipLevels: 1,
            ArraySize: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
            Usage: D3D11_USAGE_DEFAULT,
            BindFlags: (D3D11_BIND_SHADER_RESOURCE.0 | D3D11_BIND_RENDER_TARGET.0) as u32,
            ..Default::default()
        };
        let (mut texture, mut target) = (None, None);
        unsafe {
            self.device.CreateTexture2D(&desc, None, Some(&mut texture))?;
            let texture = made(texture)?;
            self.device.CreateRenderTargetView(&texture, None, Some(&mut target))?;
            Ok(Image { width, height, read: self.view(&texture)?, target: made(target)? })
        }
    }

    pub fn view(&self, texture: &ID3D11Texture2D) -> Result<View> {
        let mut view = None;
        unsafe { self.device.CreateShaderResourceView(texture, None, Some(&mut view))? };
        made(view)
    }

    pub fn vertex(&self, code: &[u8]) -> Result<ID3D11VertexShader> {
        let mut shader = None;
        unsafe { self.device.CreateVertexShader(code, None, Some(&mut shader))? };
        made(shader)
    }

    pub fn memory(&self) -> (bool, usize) {
        let mut options = D3D11_FEATURE_DATA_D3D11_OPTIONS2::default();
        let size = std::mem::size_of_val(&options) as u32;
        let asked = unsafe { self.device.CheckFeatureSupport(D3D11_FEATURE_D3D11_OPTIONS2, &mut options as *mut _ as _, size) };
        let adapter = self.device.cast::<IDXGIDevice>().and_then(|device| unsafe { device.GetAdapter()?.GetDesc() });
        (asked.is_ok() && options.UnifiedMemoryArchitecture.as_bool(), adapter.map_or(0, |desc| desc.DedicatedVideoMemory))
    }

    pub fn begin(&self) {
        let context = &self.context;
        unsafe {
            context.IASetInputLayout(None);
            context.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context.VSSetShader(&self.corner, None);
            context.PSSetSamplers(0, Some(&self.samplers));
            context.PSSetConstantBuffers(0, Some(&[Some(self.constants.clone())]));
            context.VSSetConstantBuffers(0, Some(&[Some(self.constants.clone())]));
            context.VSSetSamplers(0, Some(&self.samplers));
            context.OMSetBlendState(None, None, u32::MAX);
        }
    }

    pub fn corner(&self, corner: &ID3D11VertexShader) {
        unsafe { self.context.VSSetShader(corner, None) };
    }

    pub fn draw<T>(&self, shader: &ID3D11PixelShader, constants: &T, inputs: &[&View], targets: &[&Target], [width, height, ..]: [f32; 4]) {
        let context = &self.context;
        let mut read: [Option<View>; INPUTS] = Default::default();
        unsafe {
            context.PSSetShaderResources(0, Some(&read));
            let mut write: [Option<Target>; OUTPUTS] = Default::default();
            for (slot, &target) in write.iter_mut().zip(targets) {
                *slot = Some(target.clone());
            }
            context.OMSetRenderTargets(Some(&write), None);
            for (slot, &input) in read.iter_mut().zip(inputs) {
                *slot = Some(input.clone());
            }
            context.PSSetShaderResources(0, Some(&read));
            context.VSSetShaderResources(0, Some(&read));
            context.UpdateSubresource(&self.constants, 0, None, constants as *const T as _, 0, 0);
            context.RSSetViewports(Some(&[D3D11_VIEWPORT { Width: width, Height: height, MaxDepth: 1.0, ..Default::default() }]));
            context.PSSetShader(shader, None);
            context.Draw(3, 0);
        }
    }

    pub fn end(&self) {
        let none: [Option<View>; INPUTS] = Default::default();
        unsafe {
            self.context.PSSetShaderResources(0, Some(&none));
            self.context.VSSetShaderResources(0, Some(&none));
            self.context.OMSetRenderTargets(None, None);
        }
    }
}

pub unsafe fn borrow<T: Interface>(pointer: &*mut std::ffi::c_void) -> Result<&T> {
    T::from_raw_borrowed(pointer).ok_or_else(|| Error::new("a graphics object is missing"))
}
