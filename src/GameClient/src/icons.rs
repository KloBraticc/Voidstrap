pub const LOGO_PNG: &[u8] = include_bytes!("../assets/logo.png");

fn svg(body: &str) -> String {
    format!("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{body}</svg>")
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
pub enum Icon {
    Bell,
    Window,
    Maximize,
    Minimize,
    Close,
    Play,
    Search,
    ChevronDown,
    Check,
    User,
    Gauge,
    External,
    WinMinimize,
    WinMaximize,
    WinRestore,
}

impl Icon {
    pub fn svg(self) -> String {
        svg(match self {
            Icon::Bell => "<path d=\"M6 8a6 6 0 1 1 12 0c0 7 3 9 3 9H3s3-2 3-9\"/><path d=\"M10.3 21a1.94 1.94 0 0 0 3.4 0\"/>",
            Icon::Window => "<rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2\"/><path d=\"M3 9h18\"/><path d=\"M7 6.5h.01\"/><path d=\"M10 6.5h.01\"/>",
            Icon::Maximize => "<path d=\"M8 3H5a2 2 0 0 0-2 2v3\"/><path d=\"M21 8V5a2 2 0 0 0-2-2h-3\"/><path d=\"M3 16v3a2 2 0 0 0 2 2h3\"/><path d=\"M16 21h3a2 2 0 0 0 2-2v-3\"/>",
            Icon::Minimize => "<path d=\"M8 3v3a2 2 0 0 1-2 2H3\"/><path d=\"M21 8h-3a2 2 0 0 1-2-2V3\"/><path d=\"M3 16h3a2 2 0 0 1 2 2v3\"/><path d=\"M16 21v-3a2 2 0 0 1 2-2h3\"/>",
            Icon::Close => "<path d=\"M18 6 6 18\"/><path d=\"m6 6 12 12\"/>",
            Icon::Play => "<path d=\"M7 4.5v15a1 1 0 0 0 1.5.86l12.5-7.5a1 1 0 0 0 0-1.72L8.5 3.64A1 1 0 0 0 7 4.5z\" fill=\"currentColor\"/>",
            Icon::Search => "<circle cx=\"11\" cy=\"11\" r=\"7\"/><path d=\"m20 20-3.5-3.5\"/>",
            Icon::ChevronDown => "<path d=\"m6 9 6 6 6-6\"/>",
            Icon::Check => "<path d=\"M20 6 9 17l-5-5\"/>",
            Icon::User => "<circle cx=\"12\" cy=\"8\" r=\"4\"/><path d=\"M4 21a8 8 0 0 1 16 0\"/>",
            Icon::Gauge => "<path d=\"m12 14 4-4\"/><path d=\"M3.34 19a10 10 0 1 1 17.32 0\"/>",
            Icon::WinMinimize => "<path d=\"M5 12h14\"/>",
            Icon::WinMaximize => "<rect x=\"5\" y=\"5\" width=\"14\" height=\"14\" rx=\"2\"/>",
            Icon::WinRestore => "<rect x=\"4\" y=\"8\" width=\"12\" height=\"12\" rx=\"2\"/><path d=\"M8 8V6a2 2 0 0 1 2-2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-2\"/>",
            Icon::External => "<path d=\"M15 3h6v6\"/><path d=\"M10 14 21 3\"/><path d=\"M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6\"/>",
        })
    }
}
