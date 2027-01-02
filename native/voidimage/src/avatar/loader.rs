use super::animation::Animation;
use super::clothing::{self, Limb};
use super::mesh::Mesh;
use super::model::Model;
use super::outfit::{self, Outfit, Shape, Source};
use super::scene::Scene;
use super::texture::Texture;
use super::{assemble, work};
use std::collections::{HashMap, VecDeque};
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;
use std::sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError};

const RIGS: [&str; 2] = ["characterR15DynamicHeadV2.rbxm", "characterR15.rbxm"];
const CLASSIC_RIG: &str = "character.rbxm";
const IDLE: u64 = 507766388;
const CLASSIC_IDLE: u64 = 180435571;
const MAX_ASSET: usize = 64 * 1024 * 1024;

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Host {
    pub context: *mut c_void,
    pub fetch: unsafe extern "C" fn(*mut c_void, i64),
    pub log: unsafe extern "C" fn(*mut c_void, *const u8, usize),
    pub done: unsafe extern "C" fn(*mut c_void, *const Scene),
}

unsafe impl Send for Host {}
unsafe impl Sync for Host {}

#[derive(Clone)]
pub enum Loaded {
    Model(Arc<Model>),
    Mesh(Arc<Mesh>),
    Texture(Arc<Texture>),
    Animation(Arc<Animation>),
    Missing(Option<String>),
}

#[derive(Clone, Copy, Debug, PartialEq)]
enum Kind {
    Model,
    Mesh,
    Texture,
    Animation,
}

enum Task {
    Read(PathBuf),
    Parse(Source, Vec<u8>),
    Known(Source, Loaded),
    Finish,
}

#[derive(Default)]
struct State {
    kinds: HashMap<Source, Kind>,
    loaded: HashMap<Source, Loaded>,
    tasks: VecDeque<Task>,
    pending: usize,
    stage: usize,
    stopped: bool,
    finished: bool,
}

struct Shared {
    host: Host,
    outfit: Outfit,
    content: PathBuf,
    state: Mutex<State>,
    bell: Condvar,
}

pub struct Build(Arc<Shared>);

#[derive(Default)]
struct Cache {
    round: u64,
    entries: HashMap<Source, (u64, Loaded)>,
}

static CACHE: Mutex<Option<Cache>> = Mutex::new(None);

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

pub fn forget() {
    *lock(&CACHE) = None;
}

fn recall(source: &Source) -> Option<Loaded> {
    let mut cache = lock(&CACHE);
    let cache = cache.get_or_insert_default();
    let round = cache.round;
    cache.entries.get_mut(source).map(|(used, loaded)| {
        *used = round;
        loaded.clone()
    })
}

fn remember(loaded: &HashMap<Source, Loaded>) {
    let mut cache = lock(&CACHE);
    let cache = cache.get_or_insert_default();
    for (source, value) in loaded.iter().filter(|(_, value)| !matches!(value, Loaded::Missing(_))) {
        cache.entries.insert(source.clone(), (cache.round, value.clone()));
    }
    let round = cache.round;
    cache.entries.retain(|_, (used, _)| *used + 1 >= round);
    cache.round += 1;
}

impl Build {
    pub fn new(host: Host, outfit: Outfit, content: PathBuf) -> Build {
        Build(Arc::new(Shared { host, outfit, content, state: Mutex::default(), bell: Condvar::new() }))
    }

    pub fn start(&self) {
        self.0.begin();
        let start = |index: usize| {
            let worker = self.0.clone();
            std::thread::Builder::new().name(format!("Avatar loading {}", index + 1)).spawn(move || worker.serve()).is_ok()
        };
        if (0..work::threads()).filter(|index| start(*index)).count() == 0 {
            self.0.finish(None);
        }
    }

    pub fn supply(&self, id: i64, bytes: Option<&[u8]>) {
        let source = Source::Asset(id as u64);
        self.0.push(match bytes.filter(|bytes| !bytes.is_empty() && bytes.len() <= MAX_ASSET) {
            Some(bytes) => Task::Parse(source, bytes.to_vec()),
            None => Task::Known(source, Loaded::Missing(None)),
        });
    }

    pub fn stop(&self) {
        lock(&self.0.state).stopped = true;
    }
}

impl Shared {
    fn push(&self, task: Task) {
        lock(&self.state).tasks.push_back(task);
        self.bell.notify_one();
    }

    pub fn log(&self, text: &str) {
        unsafe { (self.host.log)(self.host.context, text.as_ptr(), text.len()) };
    }

    fn begin(&self) {
        lock(&self.state).pending += 1;
        let avatar = self.content.join("avatar");
        let rigs: &[&str] = if self.outfit.classic { &[CLASSIC_RIG] } else { &RIGS };
        match rigs.iter().map(|name| avatar.join(name)).find(|path| path.is_file()) {
            Some(path) => self.request(Source::File(path), Kind::Model),
            None => self.log("The Roblox character rig was not found in the Roblox install"),
        }
        for item in &self.outfit.items {
            if item.is_body() || item.is_accessory() || item.clothing().is_some() || item.kind == "Face" || item.kind == "IdleAnimation" && !self.outfit.classic {
                self.request(Source::Asset(item.id), Kind::Model);
            }
        }
        if self.outfit.classic || !self.outfit.wears("IdleAnimation") {
            self.request(self.default_animation(), Kind::Animation);
        }
        self.settle();
    }

    fn default_animation(&self) -> Source {
        Source::Asset(if self.outfit.classic { CLASSIC_IDLE } else { IDLE })
    }

    fn request(&self, source: Source, kind: Kind) {
        {
            let mut state = lock(&self.state);
            if state.kinds.contains_key(&source) {
                return;
            }
            state.kinds.insert(source.clone(), kind);
            state.pending += 1;
        }
        if let Some(known) = recall(&source) {
            self.push(Task::Known(source, known));
            return;
        }
        match source {
            Source::File(path) => self.push(Task::Read(path)),
            Source::Asset(id) => unsafe { (self.host.fetch)(self.host.context, id as i64) },
        }
    }

    fn want(&self, uri: &str, kind: Kind) {
        if let Some(source) = Source::find(uri, &self.content) {
            self.request(source, kind);
        }
    }

    fn want_shape(&self, shape: &Shape, is_head: bool) {
        let (meshes, pictures) = shape.needs(is_head);
        meshes.iter().for_each(|uri| self.want(uri, Kind::Mesh));
        pictures.iter().for_each(|uri| self.want(uri, Kind::Texture));
    }

    fn serve(&self) {
        loop {
            let task = {
                let mut state = lock(&self.state);
                loop {
                    if state.finished {
                        return;
                    }
                    if let Some(task) = state.tasks.pop_front() {
                        break task;
                    }
                    state = self.bell.wait(state).unwrap_or_else(PoisonError::into_inner);
                }
            };
            self.perform(task);
        }
    }

    fn perform(&self, task: Task) {
        match task {
            Task::Read(path) => {
                let bytes = std::fs::read(&path).ok();
                let source = Source::File(path);
                let loaded = bytes.map_or(Loaded::Missing(None), |bytes| self.parse(&source, &bytes));
                self.keep(source, loaded);
            }
            Task::Parse(source, bytes) => {
                let loaded = self.parse(&source, &bytes);
                self.keep(source, loaded);
            }
            Task::Known(source, loaded) => self.keep(source, loaded),
            Task::Finish => self.assemble(),
        }
    }

    fn parse(&self, source: &Source, bytes: &[u8]) -> Loaded {
        let (kind, stopped) = {
            let state = lock(&self.state);
            (state.kinds.get(source).copied(), state.stopped)
        };
        if stopped {
            return Loaded::Missing(None);
        }
        let read = || match kind? {
            Kind::Model => Some(Loaded::Model(Arc::new(Model::read(bytes)))).filter(|loaded| matches!(loaded, Loaded::Model(model) if !model.roots.is_empty())),
            Kind::Mesh => Mesh::read(bytes).map(|mesh| Loaded::Mesh(Arc::new(mesh))),
            Kind::Texture => Texture::decode(bytes).map(|texture| Loaded::Texture(Arc::new(texture))),
            Kind::Animation => Animation::read(bytes).map(|animation| Loaded::Animation(Arc::new(animation))),
        };
        let damaged = || Loaded::Missing(Some(format!("unreadable file starting with {}", bytes.iter().take(12).map(|byte| format!("{byte:02X}")).collect::<String>())));
        catch_unwind(AssertUnwindSafe(read)).ok().flatten().unwrap_or_else(damaged)
    }

    fn keep(&self, source: Source, loaded: Loaded) {
        if let (Loaded::Model(model), Source::Asset(id)) = (&loaded, &source) {
            let _ = catch_unwind(AssertUnwindSafe(|| self.follow(*id, model)));
        }
        if source == Source::find(outfit::DEFAULT_FACE, &self.content).unwrap_or(Source::Asset(0)) && matches!(loaded, Loaded::Missing(_)) {
            self.want(outfit::ONLINE_FACE, Kind::Texture);
        }
        lock(&self.state).loaded.insert(source, loaded);
        self.settle();
    }

    fn follow(&self, id: u64, model: &Model) {
        for item in self.outfit.items.iter().filter(|item| item.id == id) {
            if item.is_body() {
                if !self.outfit.classic {
                    outfit::body_shapes(model).iter().for_each(|(name, shape)| self.want_shape(shape, name == outfit::HEAD));
                }
            } else if item.is_accessory() {
                if let Some(worn) = outfit::accessory(model) {
                    self.want_shape(&worn.shape, false);
                }
            } else if let Some((class, key)) = item.clothing() {
                if let Some(uri) = outfit::template(model, class, key) {
                    self.want(&uri, Kind::Texture);
                }
            } else if item.kind == "Face" {
                if let Some(uri) = outfit::template(model, "Decal", "Texture") {
                    self.want(&uri, Kind::Texture);
                }
            } else if item.kind == "IdleAnimation" {
                let own = outfit::idle_animation(model).map(Source::Asset);
                self.request(own.unwrap_or_else(|| self.default_animation()), Kind::Animation);
            }
        }
    }

    fn settle(&self) {
        let stage = {
            let mut state = lock(&self.state);
            state.pending -= 1;
            if state.pending > 0 {
                return;
            }
            state.stage += 1;
            if state.stopped {
                state.stage = 2;
            }
            state.pending += 1;
            state.stage
        };
        if stage > 1 {
            self.push(Task::Finish);
            return;
        }
        let loaded = lock(&self.state).loaded.clone();
        let _ = catch_unwind(AssertUnwindSafe(|| {
            let found = Found { shared: self, loaded };
            if !found.loaded.values().any(|loaded| matches!(loaded, Loaded::Animation(_))) {
                self.request(self.default_animation(), Kind::Animation);
            }
            for (name, shape) in found.body().iter() {
                self.want_shape(shape, name == outfit::HEAD);
            }
            let templates = self.outfit.items.iter().any(|item| item.clothing().is_some()) || self.outfit.classic;
            if templates {
                let limbs = Limb::ALL.iter().map(|limb| if self.outfit.classic { limb.classic_template() } else { limb.template() });
                let classic = [clothing::CLASSIC_PANTS, clothing::CLASSIC_SHIRT, clothing::CLASSIC_GRAPHIC];
                for file in limbs.chain(classic.into_iter().filter(|_| self.outfit.classic)) {
                    self.want(&template_uri(file), Kind::Mesh);
                }
            }
        }));
        self.settle();
    }

    fn assemble(&self) {
        let (loaded, stopped) = {
            let mut state = lock(&self.state);
            (std::mem::take(&mut state.loaded), state.stopped)
        };
        let scene = if stopped {
            None
        } else {
            remember(&loaded);
            let found = Found { shared: self, loaded };
            catch_unwind(AssertUnwindSafe(|| assemble::scene(&found))).ok().flatten()
        };
        self.finish(scene);
    }

    fn finish(&self, scene: Option<Scene>) {
        {
            let mut state = lock(&self.state);
            if state.finished {
                return;
            }
            state.finished = true;
        }
        self.bell.notify_all();
        let scene = scene.map_or(std::ptr::null(), |scene| Arc::into_raw(Arc::new(scene)));
        unsafe { (self.host.done)(self.host.context, scene) };
    }
}

pub fn template_uri(file: &str) -> String {
    format!("rbxasset://avatar/compositing/{file}")
}

pub struct Found<'a> {
    shared: &'a Shared,
    loaded: HashMap<Source, Loaded>,
}

impl Found<'_> {
    pub fn outfit(&self) -> &Outfit {
        &self.shared.outfit
    }

    pub fn log(&self, text: &str) {
        self.shared.log(text);
    }

    fn get(&self, uri: &str) -> Option<&Loaded> {
        self.loaded.get(&Source::find(uri, &self.shared.content)?)
    }

    pub fn mesh(&self, uri: Option<&str>) -> Option<&Arc<Mesh>> {
        match self.get(uri?)? {
            Loaded::Mesh(mesh) => Some(mesh),
            _ => None,
        }
    }

    pub fn texture(&self, uri: Option<&str>) -> Option<&Arc<Texture>> {
        match self.get(uri?)? {
            Loaded::Texture(texture) => Some(texture),
            _ if uri == Some(outfit::DEFAULT_FACE) => self.texture(Some(outfit::ONLINE_FACE)),
            _ => None,
        }
    }

    pub fn item(&self, id: u64) -> Result<&Arc<Model>, String> {
        match self.loaded.get(&Source::Asset(id)) {
            Some(Loaded::Model(model)) => Ok(model),
            Some(Loaded::Missing(Some(problem))) => Err(format!("could not be read: {problem}")),
            _ => Err("could not be downloaded".to_owned()),
        }
    }

    pub fn animation(&self) -> Option<Arc<Animation>> {
        let outfit = self.outfit();
        let worn = outfit.items.iter().find(|item| item.kind == "IdleAnimation" && !outfit.classic);
        let own = worn.and_then(|item| self.item(item.id).ok()).and_then(|model| {
            let id = outfit::idle_animation(model);
            if id.is_none() {
                self.log(&format!("The equipped idle animation has an unknown layout: {}", model.outline(&[])));
            }
            id.map(Source::Asset)
        });
        let fallback = self.shared.default_animation();
        for source in own.iter().chain([&fallback]) {
            if let Some(Loaded::Animation(animation)) = self.loaded.get(source) {
                return Some(animation.clone());
            }
            self.log(&format!("The idle animation {source:?} could not be read"));
        }
        None
    }

    pub fn rig(&self) -> Option<&Arc<Model>> {
        self.loaded.iter().find_map(|(source, loaded)| match (source, loaded) {
            (Source::File(_), Loaded::Model(model)) => Some(model),
            _ => None,
        })
    }

    pub fn body(&self) -> Vec<(String, Shape)> {
        let outfit = self.outfit();
        let Some(rig) = self.rig() else { return Vec::new() };
        let mut shapes = outfit::rig_shapes(rig, outfit.classic);
        for item in outfit.items.iter().filter(|item| item.is_body()) {
            let Ok(model) = self.item(item.id) else { continue };
            if item.is_head() {
                let head = shapes.iter_mut().find(|(name, _)| name == outfit::HEAD);
                if let Some((_, head)) = head {
                    if let Some(classic) = head.classic_head(model) {
                        *head = classic;
                        continue;
                    }
                }
            }
            if outfit.classic {
                for (part, mesh) in outfit::classic_meshes(model) {
                    if let Some((_, shape)) = shapes.iter_mut().find(|(name, _)| name == part) {
                        shape.mesh = Some(mesh);
                    }
                }
                continue;
            }
            for (name, shape) in outfit::body_shapes(model) {
                match shapes.iter_mut().find(|(own, _)| *own == name) {
                    Some((_, own)) => *own = shape,
                    None => shapes.push((name, shape)),
                }
            }
        }
        if outfit.classic {
            for (name, shape) in &mut shapes {
                if let Some(mesh) = outfit::classic_mesh(name) {
                    let worn = shape.mesh.take().filter(|mesh| mesh.starts_with("rbxassetid://"));
                    *shape = Shape { attachments: std::mem::take(&mut shape.attachments), ..Shape::plain_mesh(worn.unwrap_or_else(|| mesh.to_owned())) };
                }
            }
        }
        let own_head = outfit.wears("Head");
        if (outfit.face().is_some() || own_head) && !outfit.wears("DynamicHead") {
            let face = outfit.face().and_then(|item| self.item(item.id).ok()).and_then(|model| outfit::template(model, "Decal", "Texture"));
            if let Some((_, head)) = shapes.iter_mut().find(|(name, _)| name == outfit::HEAD) {
                head.wear_face(own_head, face);
            }
        }
        shapes
    }
}
