use super::math::Vec3;
use std::ops::{Add, Mul, Sub};

pub const LANES: usize = 8;

pub type Floats = [f32; LANES];
pub type Integers = [i32; LANES];

pub trait Lanes: Copy {
    type F: Copy + Add<Output = Self::F> + Sub<Output = Self::F> + Mul<Output = Self::F>;
    type I: Copy;
    type M: Copy;

    fn splat(value: f32) -> Self::F;
    fn load(values: &Floats) -> Self::F;
    fn store(values: Self::F, to: &mut Floats);
    fn mul_add(a: Self::F, b: Self::F, c: Self::F) -> Self::F;
    fn div(a: Self::F, b: Self::F) -> Self::F;
    fn min(a: Self::F, b: Self::F) -> Self::F;
    fn max(a: Self::F, b: Self::F) -> Self::F;
    fn sqrt(a: Self::F) -> Self::F;
    fn inverse_root(a: Self::F) -> Self::F;
    fn ceil(a: Self::F) -> Self::F;
    fn floor(a: Self::F) -> Self::F;
    fn sum(a: Self::F) -> f32;
    fn greatest(a: Self::F) -> f32;
    fn at_least(a: Self::F, b: Self::F) -> Self::M;
    fn above(a: Self::F, b: Self::F) -> Self::M;
    fn both(a: Self::M, b: Self::M) -> Self::M;
    fn bits(mask: Self::M) -> u32;
    fn keep(a: Self::F, mask: Self::M) -> Self::F;
    fn pick(mask: Self::M, yes: Self::F, no: Self::F) -> Self::F;
    fn pick_int(mask: Self::M, yes: Self::I, no: Self::I) -> Self::I;
    fn splat_int(value: i32) -> Self::I;
    fn load_int(values: &Integers) -> Self::I;
    fn store_int(values: Self::I, to: &mut Integers);
    fn to_int(a: Self::F) -> Self::I;
    fn to_float(a: Self::I) -> Self::F;
    fn add_int(a: Self::I, b: Self::I) -> Self::I;
    fn mul_int(a: Self::I, b: Self::I) -> Self::I;
    fn min_int(a: Self::I, b: Self::I) -> Self::I;
    fn max_int(a: Self::I, b: Self::I) -> Self::I;
    fn byte<const SHIFT: i32>(a: Self::I) -> Self::F;
    fn pack(alpha: Self::F, red: Self::F, green: Self::F, blue: Self::F) -> Self::I;
    fn same(a: Self::I, b: Self::I) -> Self::M;
    fn turn(rows: [Self::F; 8]) -> [Self::F; 8];
    fn prefetch<T>(_: &T) {}
    unsafe fn load_pair(low: *const f32, high: *const f32) -> Self::F;
    unsafe fn read(base: *const f32, at: Self::I) -> Self::F;
    unsafe fn fetch(bases: &[*const u32; LANES], at: Self::I) -> Self::I;
}

#[inline(always)]
pub fn turn_rows<S: Lanes>(rows: [&Floats; LANES]) -> [S::F; LANES] {
    let [a, b, c, d, e, f, g, h] = rows;
    S::turn([S::load(a), S::load(b), S::load(c), S::load(d), S::load(e), S::load(f), S::load(g), S::load(h)])
}

#[inline(always)]
pub fn dot<S: Lanes>(a: [S::F; 3], b: Vec3) -> S::F {
    S::mul_add(a[0], S::splat(b.x), S::mul_add(a[1], S::splat(b.y), a[2] * S::splat(b.z)))
}

#[inline(always)]
pub fn dot_both<S: Lanes>(a: [S::F; 3], b: [S::F; 3]) -> S::F {
    S::mul_add(a[0], b[0], S::mul_add(a[1], b[1], a[2] * b[2]))
}

#[inline(always)]
pub fn minus<S: Lanes>(a: [S::F; 3], b: Vec3) -> [S::F; 3] {
    [a[0] - S::splat(b.x), a[1] - S::splat(b.y), a[2] - S::splat(b.z)]
}

#[derive(Clone, Copy)]
pub struct Plain;

#[derive(Clone, Copy)]
pub struct PlainFloats(Floats);

impl PlainFloats {
    #[inline(always)]
    fn with(self, other: Self, work: impl Fn(f32, f32) -> f32) -> Self {
        PlainFloats(std::array::from_fn(|i| work(self.0[i], other.0[i])))
    }
}

impl Add for PlainFloats {
    type Output = Self;
    #[inline(always)]
    fn add(self, other: Self) -> Self {
        self.with(other, |a, b| a + b)
    }
}

impl Sub for PlainFloats {
    type Output = Self;
    #[inline(always)]
    fn sub(self, other: Self) -> Self {
        self.with(other, |a, b| a - b)
    }
}

impl Mul for PlainFloats {
    type Output = Self;
    #[inline(always)]
    fn mul(self, other: Self) -> Self {
        self.with(other, |a, b| a * b)
    }
}

impl Lanes for Plain {
    type F = PlainFloats;
    type I = Integers;
    type M = Integers;

    #[inline(always)]
    fn splat(value: f32) -> Self::F {
        PlainFloats([value; LANES])
    }

    #[inline(always)]
    fn load(values: &Floats) -> Self::F {
        PlainFloats(*values)
    }

    #[inline(always)]
    fn store(values: Self::F, to: &mut Floats) {
        *to = values.0;
    }

    #[inline(always)]
    fn mul_add(a: Self::F, b: Self::F, c: Self::F) -> Self::F {
        a * b + c
    }

    #[inline(always)]
    fn div(a: Self::F, b: Self::F) -> Self::F {
        a.with(b, |a, b| a / b)
    }

    #[inline(always)]
    fn min(a: Self::F, b: Self::F) -> Self::F {
        a.with(b, |a, b| if a < b { a } else { b })
    }

    #[inline(always)]
    fn max(a: Self::F, b: Self::F) -> Self::F {
        a.with(b, |a, b| if a > b { a } else { b })
    }

    #[inline(always)]
    fn sqrt(a: Self::F) -> Self::F {
        PlainFloats(a.0.map(f32::sqrt))
    }

    #[inline(always)]
    fn inverse_root(a: Self::F) -> Self::F {
        PlainFloats(a.0.map(|value| 1.0 / value.sqrt()))
    }

    #[inline(always)]
    fn ceil(a: Self::F) -> Self::F {
        PlainFloats(a.0.map(|value| {
            let whole = value as i32 as f32;
            whole + (whole < value) as i32 as f32
        }))
    }

    #[inline(always)]
    fn floor(a: Self::F) -> Self::F {
        PlainFloats(a.0.map(|value| {
            let whole = value as i32 as f32;
            whole - (whole > value) as i32 as f32
        }))
    }

    #[inline(always)]
    fn sum(a: Self::F) -> f32 {
        a.0.iter().sum()
    }

    #[inline(always)]
    fn greatest(a: Self::F) -> f32 {
        a.0.into_iter().fold(f32::MIN, |a, b| if a > b { a } else { b })
    }

    #[inline(always)]
    fn at_least(a: Self::F, b: Self::F) -> Self::M {
        std::array::from_fn(|i| -((a.0[i] >= b.0[i]) as i32))
    }

    #[inline(always)]
    fn above(a: Self::F, b: Self::F) -> Self::M {
        std::array::from_fn(|i| -((a.0[i] > b.0[i]) as i32))
    }

    #[inline(always)]
    fn both(a: Self::M, b: Self::M) -> Self::M {
        std::array::from_fn(|i| a[i] & b[i])
    }

    #[inline(always)]
    fn bits(mask: Self::M) -> u32 {
        mask.iter().enumerate().fold(0, |bits, (i, lane)| bits | ((*lane & 1) as u32) << i)
    }

    #[inline(always)]
    fn keep(a: Self::F, mask: Self::M) -> Self::F {
        PlainFloats(std::array::from_fn(|i| f32::from_bits(a.0[i].to_bits() & mask[i] as u32)))
    }

    #[inline(always)]
    fn pick(mask: Self::M, yes: Self::F, no: Self::F) -> Self::F {
        PlainFloats(std::array::from_fn(|i| if mask[i] != 0 { yes.0[i] } else { no.0[i] }))
    }

    #[inline(always)]
    fn pick_int(mask: Self::M, yes: Self::I, no: Self::I) -> Self::I {
        std::array::from_fn(|i| if mask[i] != 0 { yes[i] } else { no[i] })
    }

    #[inline(always)]
    fn splat_int(value: i32) -> Self::I {
        [value; LANES]
    }

    #[inline(always)]
    fn load_int(values: &Integers) -> Self::I {
        *values
    }

    #[inline(always)]
    fn store_int(values: Self::I, to: &mut Integers) {
        *to = values;
    }

    #[inline(always)]
    fn to_int(a: Self::F) -> Self::I {
        a.0.map(|value| value as i32)
    }

    #[inline(always)]
    fn to_float(a: Self::I) -> Self::F {
        PlainFloats(a.map(|value| value as f32))
    }

    #[inline(always)]
    fn add_int(a: Self::I, b: Self::I) -> Self::I {
        std::array::from_fn(|i| a[i].wrapping_add(b[i]))
    }

    #[inline(always)]
    fn mul_int(a: Self::I, b: Self::I) -> Self::I {
        std::array::from_fn(|i| a[i].wrapping_mul(b[i]))
    }

    #[inline(always)]
    fn min_int(a: Self::I, b: Self::I) -> Self::I {
        std::array::from_fn(|i| a[i].min(b[i]))
    }

    #[inline(always)]
    fn max_int(a: Self::I, b: Self::I) -> Self::I {
        std::array::from_fn(|i| a[i].max(b[i]))
    }

    #[inline(always)]
    fn byte<const SHIFT: i32>(a: Self::I) -> Self::F {
        PlainFloats(a.map(|value| (value >> SHIFT & 255) as f32))
    }

    #[inline(always)]
    fn pack(alpha: Self::F, red: Self::F, green: Self::F, blue: Self::F) -> Self::I {
        std::array::from_fn(|i| (alpha.0[i] as i32) << 24 | (red.0[i] as i32) << 16 | (green.0[i] as i32) << 8 | blue.0[i] as i32)
    }

    #[inline(always)]
    fn same(a: Self::I, b: Self::I) -> Self::M {
        std::array::from_fn(|i| -((a[i] == b[i]) as i32))
    }

    #[inline(always)]
    fn turn(rows: [Self::F; 8]) -> [Self::F; 8] {
        std::array::from_fn(|i| PlainFloats(std::array::from_fn(|k| rows[k].0[i])))
    }

    #[inline(always)]
    unsafe fn load_pair(low: *const f32, high: *const f32) -> Self::F {
        PlainFloats(std::array::from_fn(|i| if i < 4 { *low.add(i) } else { *high.add(i - 4) }))
    }

    #[inline(always)]
    unsafe fn read(base: *const f32, at: Self::I) -> Self::F {
        PlainFloats(at.map(|index| *base.add(index as usize)))
    }

    #[inline(always)]
    unsafe fn fetch(bases: &[*const u32; LANES], at: Self::I) -> Self::I {
        std::array::from_fn(|i| *bases[i].add(at[i] as usize) as i32)
    }
}

#[cfg(target_arch = "x86_64")]
pub use wide::Wide;

#[cfg(target_arch = "x86_64")]
pub fn has_wide() -> bool {
    std::arch::is_x86_feature_detected!("avx2") && std::arch::is_x86_feature_detected!("fma")
}

#[cfg(target_arch = "x86_64")]
mod wide {
    use super::{Floats, Integers, Lanes, LANES};
    use std::arch::x86_64::*;
    use std::ops::{Add, Mul, Sub};

    #[derive(Clone, Copy)]
    pub struct Wide;

    #[derive(Clone, Copy)]
    pub struct WideFloats(__m256);

    impl Add for WideFloats {
        type Output = Self;
        #[inline(always)]
        fn add(self, other: Self) -> Self {
            WideFloats(unsafe { _mm256_add_ps(self.0, other.0) })
        }
    }

    impl Sub for WideFloats {
        type Output = Self;
        #[inline(always)]
        fn sub(self, other: Self) -> Self {
            WideFloats(unsafe { _mm256_sub_ps(self.0, other.0) })
        }
    }

    impl Mul for WideFloats {
        type Output = Self;
        #[inline(always)]
        fn mul(self, other: Self) -> Self {
            WideFloats(unsafe { _mm256_mul_ps(self.0, other.0) })
        }
    }

    impl Lanes for Wide {
        type F = WideFloats;
        type I = __m256i;
        type M = __m256;

        #[inline(always)]
        fn splat(value: f32) -> Self::F {
            WideFloats(unsafe { _mm256_set1_ps(value) })
        }

        #[inline(always)]
        fn load(values: &Floats) -> Self::F {
            WideFloats(unsafe { _mm256_loadu_ps(values.as_ptr()) })
        }

        #[inline(always)]
        fn store(values: Self::F, to: &mut Floats) {
            unsafe { _mm256_storeu_ps(to.as_mut_ptr(), values.0) }
        }

        #[inline(always)]
        fn mul_add(a: Self::F, b: Self::F, c: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_fmadd_ps(a.0, b.0, c.0) })
        }

        #[inline(always)]
        fn div(a: Self::F, b: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_div_ps(a.0, b.0) })
        }

        #[inline(always)]
        fn min(a: Self::F, b: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_min_ps(a.0, b.0) })
        }

        #[inline(always)]
        fn max(a: Self::F, b: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_max_ps(a.0, b.0) })
        }

        #[inline(always)]
        fn sqrt(a: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_sqrt_ps(a.0) })
        }

        #[inline(always)]
        fn inverse_root(a: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_rsqrt_ps(a.0) })
        }

        #[inline(always)]
        fn ceil(a: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_ceil_ps(a.0) })
        }

        #[inline(always)]
        fn floor(a: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_floor_ps(a.0) })
        }

        #[inline(always)]
        fn sum(a: Self::F) -> f32 {
            unsafe {
                let half = _mm_add_ps(_mm256_castps256_ps128(a.0), _mm256_extractf128_ps::<1>(a.0));
                let pair = _mm_add_ps(half, _mm_movehl_ps(half, half));
                _mm_cvtss_f32(_mm_add_ss(pair, _mm_movehdup_ps(pair)))
            }
        }

        #[inline(always)]
        fn greatest(a: Self::F) -> f32 {
            unsafe {
                let half = _mm_max_ps(_mm256_castps256_ps128(a.0), _mm256_extractf128_ps::<1>(a.0));
                let pair = _mm_max_ps(half, _mm_movehl_ps(half, half));
                _mm_cvtss_f32(_mm_max_ss(pair, _mm_movehdup_ps(pair)))
            }
        }

        #[inline(always)]
        fn at_least(a: Self::F, b: Self::F) -> Self::M {
            unsafe { _mm256_cmp_ps::<_CMP_GE_OQ>(a.0, b.0) }
        }

        #[inline(always)]
        fn above(a: Self::F, b: Self::F) -> Self::M {
            unsafe { _mm256_cmp_ps::<_CMP_GT_OQ>(a.0, b.0) }
        }

        #[inline(always)]
        fn both(a: Self::M, b: Self::M) -> Self::M {
            unsafe { _mm256_and_ps(a, b) }
        }

        #[inline(always)]
        fn bits(mask: Self::M) -> u32 {
            unsafe { _mm256_movemask_ps(mask) as u32 }
        }

        #[inline(always)]
        fn keep(a: Self::F, mask: Self::M) -> Self::F {
            WideFloats(unsafe { _mm256_and_ps(a.0, mask) })
        }

        #[inline(always)]
        fn pick(mask: Self::M, yes: Self::F, no: Self::F) -> Self::F {
            WideFloats(unsafe { _mm256_blendv_ps(no.0, yes.0, mask) })
        }

        #[inline(always)]
        fn pick_int(mask: Self::M, yes: Self::I, no: Self::I) -> Self::I {
            unsafe { _mm256_blendv_epi8(no, yes, _mm256_castps_si256(mask)) }
        }

        #[inline(always)]
        fn splat_int(value: i32) -> Self::I {
            unsafe { _mm256_set1_epi32(value) }
        }

        #[inline(always)]
        fn load_int(values: &Integers) -> Self::I {
            unsafe { _mm256_loadu_si256(values.as_ptr().cast()) }
        }

        #[inline(always)]
        fn store_int(values: Self::I, to: &mut Integers) {
            unsafe { _mm256_storeu_si256(to.as_mut_ptr().cast(), values) }
        }

        #[inline(always)]
        fn to_int(a: Self::F) -> Self::I {
            unsafe { _mm256_cvttps_epi32(a.0) }
        }

        #[inline(always)]
        fn to_float(a: Self::I) -> Self::F {
            WideFloats(unsafe { _mm256_cvtepi32_ps(a) })
        }

        #[inline(always)]
        fn add_int(a: Self::I, b: Self::I) -> Self::I {
            unsafe { _mm256_add_epi32(a, b) }
        }

        #[inline(always)]
        fn mul_int(a: Self::I, b: Self::I) -> Self::I {
            unsafe { _mm256_mullo_epi32(a, b) }
        }

        #[inline(always)]
        fn min_int(a: Self::I, b: Self::I) -> Self::I {
            unsafe { _mm256_min_epi32(a, b) }
        }

        #[inline(always)]
        fn max_int(a: Self::I, b: Self::I) -> Self::I {
            unsafe { _mm256_max_epi32(a, b) }
        }

        #[inline(always)]
        fn byte<const SHIFT: i32>(a: Self::I) -> Self::F {
            WideFloats(unsafe { _mm256_cvtepi32_ps(_mm256_and_si256(_mm256_srli_epi32::<SHIFT>(a), _mm256_set1_epi32(255))) })
        }

        #[inline(always)]
        fn pack(alpha: Self::F, red: Self::F, green: Self::F, blue: Self::F) -> Self::I {
            unsafe {
                let high = _mm256_or_si256(_mm256_slli_epi32::<24>(_mm256_cvttps_epi32(alpha.0)), _mm256_slli_epi32::<16>(_mm256_cvttps_epi32(red.0)));
                let low = _mm256_or_si256(_mm256_slli_epi32::<8>(_mm256_cvttps_epi32(green.0)), _mm256_cvttps_epi32(blue.0));
                _mm256_or_si256(high, low)
            }
        }

        #[inline(always)]
        fn same(a: Self::I, b: Self::I) -> Self::M {
            unsafe { _mm256_castsi256_ps(_mm256_cmpeq_epi32(a, b)) }
        }

        #[inline(always)]
        fn turn(rows: [Self::F; 8]) -> [Self::F; 8] {
            unsafe {
                let [r0, r1, r2, r3, r4, r5, r6, r7] = rows;
                let (a, b) = (_mm256_unpacklo_ps(r0.0, r1.0), _mm256_unpacklo_ps(r2.0, r3.0));
                let (c, d) = (_mm256_unpacklo_ps(r4.0, r5.0), _mm256_unpacklo_ps(r6.0, r7.0));
                let (e, f) = (_mm256_unpackhi_ps(r0.0, r1.0), _mm256_unpackhi_ps(r2.0, r3.0));
                let (g, h) = (_mm256_unpackhi_ps(r4.0, r5.0), _mm256_unpackhi_ps(r6.0, r7.0));
                let (a0, a1) = (_mm256_shuffle_ps::<0x44>(a, b), _mm256_shuffle_ps::<0xEE>(a, b));
                let (a2, a3) = (_mm256_shuffle_ps::<0x44>(e, f), _mm256_shuffle_ps::<0xEE>(e, f));
                let (b0, b1) = (_mm256_shuffle_ps::<0x44>(c, d), _mm256_shuffle_ps::<0xEE>(c, d));
                let (b2, b3) = (_mm256_shuffle_ps::<0x44>(g, h), _mm256_shuffle_ps::<0xEE>(g, h));
                [
                    WideFloats(_mm256_permute2f128_ps::<0x20>(a0, b0)),
                    WideFloats(_mm256_permute2f128_ps::<0x20>(a1, b1)),
                    WideFloats(_mm256_permute2f128_ps::<0x20>(a2, b2)),
                    WideFloats(_mm256_permute2f128_ps::<0x20>(a3, b3)),
                    WideFloats(_mm256_permute2f128_ps::<0x31>(a0, b0)),
                    WideFloats(_mm256_permute2f128_ps::<0x31>(a1, b1)),
                    WideFloats(_mm256_permute2f128_ps::<0x31>(a2, b2)),
                    WideFloats(_mm256_permute2f128_ps::<0x31>(a3, b3)),
                ]
            }
        }

        #[inline(always)]
        fn prefetch<T>(value: &T) {
            unsafe { _mm_prefetch::<_MM_HINT_T0>((value as *const T).cast()) }
        }

        #[inline(always)]
        unsafe fn load_pair(low: *const f32, high: *const f32) -> Self::F {
            WideFloats(_mm256_insertf128_ps::<1>(_mm256_castps128_ps256(_mm_loadu_ps(low)), _mm_loadu_ps(high)))
        }

        #[inline(always)]
        unsafe fn read(base: *const f32, at: Self::I) -> Self::F {
            let mut index = [0i32; LANES];
            Self::store_int(at, &mut index);
            let [a, b, c, d, e, f, g, h] = index;
            WideFloats(_mm256_setr_ps(
                *base.add(a as usize),
                *base.add(b as usize),
                *base.add(c as usize),
                *base.add(d as usize),
                *base.add(e as usize),
                *base.add(f as usize),
                *base.add(g as usize),
                *base.add(h as usize),
            ))
        }

        #[inline(always)]
        unsafe fn fetch(bases: &[*const u32; LANES], at: Self::I) -> Self::I {
            let mut index = [0i32; LANES];
            Self::store_int(at, &mut index);
            let [a, b, c, d, e, f, g, h] = index;
            _mm256_setr_epi32(
                *bases[0].add(a as usize) as i32,
                *bases[1].add(b as usize) as i32,
                *bases[2].add(c as usize) as i32,
                *bases[3].add(d as usize) as i32,
                *bases[4].add(e as usize) as i32,
                *bases[5].add(f as usize) as i32,
                *bases[6].add(g as usize) as i32,
                *bases[7].add(h as usize) as i32,
            )
        }
    }
}

macro_rules! with_lanes {
    ($($access:vis unsafe fn $name:ident($($argument:ident: $kind:ty),* $(,)?) $(-> $result:ty)? => $body:ident;)+) => {$(
        #[inline]
        $access unsafe fn $name($($argument: $kind),*) $(-> $result)? {
            #[cfg(target_arch = "x86_64")]
            {
                #[target_feature(enable = "avx2,fma")]
                unsafe fn wide($($argument: $kind),*) $(-> $result)? {
                    $body::<$crate::avatar::lanes::Wide>($($argument),*)
                }
                if $crate::avatar::lanes::has_wide() {
                    return wide($($argument),*);
                }
            }
            $body::<$crate::avatar::lanes::Plain>($($argument),*)
        }
    )+};
}

pub(crate) use with_lanes;

#[cfg(test)]
mod tests {
    use super::*;

    fn results<S: Lanes>() -> Vec<Floats> {
        let a = S::load(&[0.5, -1.25, 3.0, 7.75, -8.5, 0.0, 2.25, 100.0]);
        let b = S::load(&[1.5, 2.0, -3.0, 0.25, 4.0, 1.0, 2.25, 0.125]);
        let more = S::at_least(a, b);
        let whole = S::to_int(a);
        let rows: [S::F; 8] = std::array::from_fn(|i| a + S::splat(i as f32));
        let numbers: Vec<f32> = (0..16).map(|i| i as f32).collect();
        let values = [a + b, a - b, a * b, S::mul_add(a, b, a), S::div(a, b), S::min(a, b), S::max(a, b), S::floor(a), S::ceil(a), S::keep(a, more), S::pick(S::above(a, b), a, b), S::to_float(whole), S::to_float(S::mul_int(whole, S::splat_int(3))), S::to_float(S::pick_int(S::same(whole, S::splat_int(3)), S::splat_int(9), whole)), S::byte::<8>(S::splat_int(0x1234)), S::to_float(S::pack(S::splat(1.0), S::splat(200.9), S::max(b, S::splat(0.0)), S::splat(255.0))), S::turn(rows)[2], unsafe { S::load_pair(numbers.as_ptr(), numbers.as_ptr().add(9)) }, unsafe { S::read(numbers.as_ptr(), S::max_int(S::splat_int(1), S::min_int(whole, S::splat_int(15)))) }, S::splat(S::sum(a)), S::splat(S::greatest(a)), S::splat(S::bits(more) as f32)];
        values
            .into_iter()
            .map(|value| {
                let mut out = [0.0; LANES];
                S::store(value, &mut out);
                out
            })
            .collect()
    }

    #[test]
    #[cfg(target_arch = "x86_64")]
    fn both_kinds_give_the_same_numbers() {
        if has_wide() {
            assert_eq!(results::<Plain>(), results::<Wide>());
        }
    }
}
