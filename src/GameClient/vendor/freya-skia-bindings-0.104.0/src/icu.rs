#[cfg(windows)]
pub fn init() {
    #[cfg(feature = "embed-icudtl")]
    {
        use std::sync::Mutex;

        static icudtl: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/skia/icudtl.dat"));
        static MUTEX: Mutex<()> = Mutex::new(());

        let lock = MUTEX.lock().unwrap();
        unsafe { crate::C_SetICU(&icudtl[0] as &'static u8 as *const u8 as _) };
        drop(lock);
    }
}

#[cfg(not(windows))]
pub fn init() {}
