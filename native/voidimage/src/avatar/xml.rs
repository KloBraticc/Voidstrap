use super::math::{vec3, Frame};
use super::model::{used_name, Model, Node};

const MAX_NODES: usize = 50_000;
const MAX_DEPTH: usize = 256;

#[derive(Default)]
struct Element {
    name: String,
    attributes: Vec<(String, String)>,
    text: String,
    children: Vec<Element>,
}

impl Element {
    fn attribute(&self, name: &str) -> Option<&str> {
        self.attributes.iter().find(|(key, _)| key == name).map(|(_, value)| value.as_str())
    }

    fn child(&self, name: &str) -> Option<&Element> {
        self.children.iter().find(|child| child.name == name)
    }

    fn number(&self, name: &str, fallback: f64) -> f64 {
        self.child(name).and_then(|child| child.text.trim().parse::<f64>().ok()).filter(|value| value.is_finite()).unwrap_or(fallback)
    }
}

pub fn read_model(data: &[u8]) -> Option<Model> {
    let text = String::from_utf8_lossy(data);
    let root = parse(text.trim_start_matches('\u{feff}'))?;
    if root.name != "roblox" {
        return None;
    }
    let mut nodes = Vec::new();
    for item in root.children.iter().filter(|child| child.name == "Item") {
        add_item(item, None, &mut nodes);
    }
    Some(Model::connect(nodes))
}

fn add_item(item: &Element, parent: Option<usize>, nodes: &mut Vec<Node>) {
    if nodes.len() >= MAX_NODES {
        return;
    }
    let index = nodes.len();
    let mut node = Node::new(item.attribute("class").unwrap_or_default().into());
    node.parent = parent;
    for property in item.child("Properties").map(|all| all.children.as_slice()).unwrap_or_default() {
        if let Some(name) = property.attribute("name").and_then(used_name) {
            add_property(&mut node, name, property);
        }
    }
    nodes.push(node);
    for child in item.children.iter().filter(|child| child.name == "Item") {
        add_item(child, Some(index), nodes);
    }
}

fn add_property(node: &mut Node, key: &'static str, property: &Element) {
    match property.name.as_str() {
        "string" if key == "Name" => node.name = property.text.clone(),
        "string" | "ProtectedString" => {
            node.texts.insert(key, property.text.clone());
        }
        "Content" | "ContentId" => {
            let source = property.child("url").or_else(|| property.child("uri"));
            node.texts.insert(key, source.map(|value| value.text.clone()).unwrap_or_default());
        }
        "Vector3" => {
            let axis = |axis: &str| property.number(axis, 0.0) as f32;
            node.vectors.insert(key, vec3(axis("X"), axis("Y"), axis("Z")));
        }
        "Color3" | "Color3uint8" => {
            if property.child("R").is_some() {
                let channel = |channel: &str| property.number(channel, 0.0) as f32;
                node.vectors.insert(key, vec3(channel("R"), channel("G"), channel("B")));
            } else if let Ok(packed) = property.text.trim().parse::<u32>() {
                let channel = |shift: u32| (packed >> shift & 255) as f32 / 255.0;
                node.vectors.insert(key, vec3(channel(16), channel(8), channel(0)));
            }
        }
        "CoordinateFrame" => {
            let value = |name: &str| property.number(name, 0.0);
            let straight = |name: &str| property.number(name, 1.0);
            let rotation = [
                [straight("R00"), value("R01"), value("R02")],
                [value("R10"), straight("R11"), value("R12")],
                [value("R20"), value("R21"), straight("R22")],
            ];
            node.frames.insert(key, Frame { position: [value("X"), value("Y"), value("Z")], rotation });
        }
        "bool" => {
            node.numbers.insert(key, (property.text.trim() == "true") as u8 as f64);
        }
        "float" | "double" | "int" | "int64" | "token" => {
            if let Some(number) = property.text.trim().parse::<f64>().ok().filter(|number| number.is_finite()) {
                node.numbers.insert(key, number);
            }
        }
        _ => {}
    }
}

fn parse(text: &str) -> Option<Element> {
    let mut open: Vec<Element> = Vec::new();
    let mut rest = text;
    loop {
        let start = rest.find('<')?;
        if let Some(current) = open.last_mut() {
            current.text.push_str(&unescape(&rest[..start]));
        }
        rest = &rest[start..];
        if let Some(body) = rest.strip_prefix("<![CDATA[") {
            let end = body.find("]]>")?;
            open.last_mut()?.text.push_str(&body[..end]);
            rest = &body[end + 3..];
        } else if rest.starts_with("<!--") {
            rest = &rest[rest.find("-->")? + 3..];
        } else if rest.starts_with("<?") || rest.starts_with("<!") {
            rest = &rest[rest.find('>')? + 1..];
        } else if let Some(body) = rest.strip_prefix("</") {
            rest = &body[body.find('>')? + 1..];
            let done = open.pop()?;
            match open.last_mut() {
                Some(parent) => parent.children.push(done),
                None => return Some(done),
            }
        } else {
            let (element, closed, after) = parse_tag(&rest[1..])?;
            rest = after;
            if !closed {
                open.push(element);
                if open.len() > MAX_DEPTH {
                    return None;
                }
            } else if let Some(parent) = open.last_mut() {
                parent.children.push(element);
            } else {
                return Some(element);
            }
        }
    }
}

fn parse_tag(text: &str) -> Option<(Element, bool, &str)> {
    let name_end = text.find(|c: char| c.is_whitespace() || c == '>' || c == '/')?;
    let mut element = Element { name: local_name(&text[..name_end]).to_owned(), ..Element::default() };
    let mut rest = text[name_end..].trim_start();
    loop {
        if let Some(after) = rest.strip_prefix("/>") {
            return Some((element, true, after));
        }
        if let Some(after) = rest.strip_prefix('>') {
            return Some((element, false, after));
        }
        let equals = rest.find('=')?;
        let name = local_name(rest[..equals].trim()).to_owned();
        let value = rest[equals + 1..].trim_start();
        let quote = value.chars().next().filter(|c| matches!(c, '"' | '\''))?;
        let end = value[1..].find(quote)?;
        element.attributes.push((name, unescape(&value[1..=end])));
        rest = value[end + 2..].trim_start();
    }
}

fn local_name(name: &str) -> &str {
    name.rsplit(':').next().unwrap_or(name)
}

fn unescape(text: &str) -> String {
    let mut output = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(start) = rest.find('&') {
        output.push_str(&rest[..start]);
        rest = &rest[start..];
        let Some(end) = rest.find(';') else { break };
        let value = match &rest[1..end] {
            "lt" => Some('<'),
            "gt" => Some('>'),
            "amp" => Some('&'),
            "quot" => Some('"'),
            "apos" => Some('\''),
            code => code.strip_prefix("#x").map(|hex| u32::from_str_radix(hex, 16)).or_else(|| code.strip_prefix('#').map(str::parse)).and_then(Result::ok).and_then(char::from_u32),
        };
        match value {
            Some(value) => output.push(value),
            None => output.push_str(&rest[..=end]),
        }
        rest = &rest[end + 1..];
    }
    output.push_str(rest);
    output
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_items_and_properties() {
        let text = r#"<?xml version="1.0"?><roblox version="4"><!-- x --><Item class="Accessory" referent="A"><Properties><string name="Name">Hat &amp; co</string></Properties><Item class="Part"><Properties><Vector3 name="size"><X>1</X><Y>2</Y><Z>3</Z></Vector3><Content name="MeshId"><url>rbxassetid://12</url></Content><Content name="Empty"><null></null></Content></Properties></Item></Item></roblox>"#;
        let model = read_model(text.as_bytes()).unwrap();
        assert_eq!(model.nodes[0].name, "Hat & co");
        assert_eq!(model.nodes[1].vectors.get("size"), Some(&vec3(1.0, 2.0, 3.0)));
        assert_eq!(model.nodes[1].texts.get("MeshId").unwrap(), "rbxassetid://12");
        assert_eq!(model.roots, [0]);
        for length in 0..text.len() {
            read_model(&text.as_bytes()[..length]);
        }
    }
}
