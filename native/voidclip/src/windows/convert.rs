use super::screen::{surface, Gpu, Picture};
use crate::error::{Code, Error, Result};
use windows::core::{s, PCSTR};
use windows::Win32::Graphics::Direct3D::Fxc::D3DCompile;
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;

const SOURCE: &str = include_str!("convert.hlsl");

struct Pass {
    shader: ID3D11PixelShader,
    settings: ID3D11Buffer,
    format: DXGI_FORMAT,
    divisor: f32,
    black: [f32; 4],
}

pub struct Converter {
    gpu: Gpu,
    size: (u32, u32),
    corner: ID3D11VertexShader,
    sampler: ID3D11SamplerState,
    passes: [Pass; 2],
}

fn missing() -> Error {
    Error::new(Code::NoCapture, "the graphics card refused a resource")
}

fn compile(name: PCSTR, target: PCSTR) -> Result<Vec<u8>> {
    unsafe {
        let mut code = None;
        D3DCompile(SOURCE.as_ptr() as _, SOURCE.len(), None, None, None, name, target, 0, 0, &mut code, None)?;
        let code: ID3DBlob = code.ok_or_else(missing)?;
        Ok(std::slice::from_raw_parts(code.GetBufferPointer() as *const u8, code.GetBufferSize()).to_vec())
    }
}

impl Converter {
    pub fn new(gpu: &Gpu, size: (u32, u32)) -> Result<Self> {
        let pass = |name, format, divisor, black| -> Result<Pass> {
            let (mut shader, mut settings) = (None, None);
            let desc = D3D11_BUFFER_DESC { ByteWidth: 48, BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32, ..Default::default() };
            unsafe {
                gpu.device.CreatePixelShader(&compile(name, s!("ps_4_0"))?, None, Some(&mut shader))?;
                gpu.device.CreateBuffer(&desc, None, Some(&mut settings))?;
            }
            Ok(Pass { shader: shader.ok_or_else(missing)?, settings: settings.ok_or_else(missing)?, format, divisor, black })
        };
        let passes = [
            pass(s!("luma"), DXGI_FORMAT_R8_UNORM, 1.0, [16.0 / 255.0; 4])?,
            pass(s!("chroma"), DXGI_FORMAT_R8G8_UNORM, 2.0, [128.0 / 255.0; 4])?,
        ];
        let (mut corner, mut sampler) = (None, None);
        let desc = D3D11_SAMPLER_DESC {
            Filter: D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU: D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV: D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW: D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc: D3D11_COMPARISON_NEVER,
            ..Default::default()
        };
        unsafe {
            gpu.device.CreateVertexShader(&compile(s!("corner"), s!("vs_4_0"))?, None, Some(&mut corner))?;
            gpu.device.CreateSamplerState(&desc, Some(&mut sampler))?;
        }
        Ok(Converter { gpu: gpu.clone(), size, corner: corner.ok_or_else(missing)?, sampler: sampler.ok_or_else(missing)?, passes })
    }

    pub fn target(&self) -> Result<ID3D11Texture2D> {
        self.gpu.texture(&surface(self.size.0, self.size.1, DXGI_FORMAT_NV12, D3D11_BIND_RENDER_TARGET))
    }

    pub fn draw(&self, picture: &Picture, target: &ID3D11Texture2D, slice: u32) -> Result<()> {
        let context = &self.gpu.context;
        let [width, height] = [self.size.0 as f32, self.size.1 as f32];
        let from = [picture.size.0 as f32, picture.size.1 as f32];
        let scale = (width / from[0]).min(height / from[1]);
        let even = |side: f32, limit: f32| if limit - side < 2.0 { limit } else { (side / 2.0).round() * 2.0 };
        let shown = [even(from[0] * scale, width), even(from[1] * scale, height)];
        let corner = [((width - shown[0]) / 4.0).floor() * 2.0, ((height - shown[1]) / 4.0).floor() * 2.0];
        let turn: [f32; 4] = match picture.rotation {
            DXGI_MODE_ROTATION_ROTATE90 => [0.0, 1.0, -1.0, 0.0],
            DXGI_MODE_ROTATION_ROTATE180 => [-1.0, 0.0, 0.0, -1.0],
            DXGI_MODE_ROTATION_ROTATE270 => [0.0, -1.0, 1.0, 0.0],
            _ => [1.0, 0.0, 0.0, 1.0],
        };
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        unsafe {
            target.GetDesc(&mut desc);
            context.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context.VSSetShader(&self.corner, None);
            context.PSSetShaderResources(0, Some(&[Some(picture.view.clone())]));
            context.PSSetSamplers(0, Some(&[Some(self.sampler.clone())]));
            for pass in &self.passes {
                let cosited = pass.divisor > 1.0;
                let reach = |side: usize| (0.5 * pass.divisor / shown[side] - 1.0 / from[side]).max(0.0);
                let half = 0.5 / shown[0];
                let shift = if cosited { half } else { 0.0 };
                let spread = [if cosited { half.max(reach(0)) } else { reach(0) }, reach(1)];
                let settings = [turn[0], turn[1], turn[2], turn[3], shift, 0.0, spread[0], spread[1], picture.gain, 0.0, 0.0, 0.0];
                context.UpdateSubresource(&pass.settings, 0, None, settings.as_ptr() as _, 0, 0);
                let mut view = D3D11_RENDER_TARGET_VIEW_DESC { Format: pass.format, ViewDimension: D3D11_RTV_DIMENSION_TEXTURE2D, ..Default::default() };
                if desc.ArraySize > 1 {
                    view.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
                    view.Anonymous.Texture2DArray = D3D11_TEX2D_ARRAY_RTV { MipSlice: 0, FirstArraySlice: slice, ArraySize: 1 };
                }
                let mut plane = None;
                self.gpu.device.CreateRenderTargetView(target, Some(&view), Some(&mut plane))?;
                let plane = plane.ok_or_else(missing)?;
                context.OMSetRenderTargets(Some(&[Some(plane.clone())]), None);
                if shown != [width, height] {
                    context.ClearRenderTargetView(&plane, &pass.black);
                }
                context.RSSetViewports(Some(&[D3D11_VIEWPORT {
                    TopLeftX: corner[0] / pass.divisor,
                    TopLeftY: corner[1] / pass.divisor,
                    Width: shown[0] / pass.divisor,
                    Height: shown[1] / pass.divisor,
                    MinDepth: 0.0,
                    MaxDepth: 1.0,
                }]));
                context.PSSetConstantBuffers(0, Some(&[Some(pass.settings.clone())]));
                context.PSSetShader(&pass.shader, None);
                context.Draw(3, 0);
            }
            context.OMSetRenderTargets(None, None);
            context.PSSetShaderResources(0, Some(&[None]));
        }
        Ok(())
    }
}
