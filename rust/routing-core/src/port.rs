//! Exchange-independent decisions for one message, in original recipient order.

#![forbid(unsafe_code)]

use serde::{Deserialize, Serialize};
use std::fmt::Write;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Request {
    envelope: Option<String>,
    from: Option<String>,
    sender: Option<String>,
    recipients: Vec<Option<String>>,
    config: Config,
    // RegexOptions.IgnoreCase on the host may also match İ against i.
    #[serde(default)]
    match_dotted_i: bool,
}

fn enabled() -> bool {
    true
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Config {
    #[serde(default = "enabled")]
    enable_send_as_alias: bool,
    #[serde(default = "enabled")]
    enable_sender_based_routing: bool,
    #[serde(default = "enabled")]
    bypass_local_recipients: bool,
    #[serde(default)]
    route_by_header_from: bool,
    #[serde(default = "enabled")]
    validate_proxy_addresses: bool,
    #[serde(default)]
    block_if_no_alias: bool,
    #[serde(default)]
    local_domains: Vec<Option<String>>,
    #[serde(default)]
    routing_rules: Vec<Rule>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Rule {
    #[serde(default = "enabled")]
    enabled: bool,
    sender_address: Option<String>,
    sender_domain: Option<String>,
    recipient_address: Option<String>,
    recipient_domain: Option<String>,
    connector_address_space: Option<String>,
    send_as_alias: Option<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Decision<'a> {
    from: Option<String>,
    envelope: Option<String>,
    routes: Vec<Route<'a>>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Route<'a> {
    rule: isize,
    address_space: Option<&'a str>,
    local: bool,
}

fn present(field: &Option<String>) -> Option<&str> {
    field.as_deref().filter(|s| !s.is_empty())
}

// .NET ToLowerInvariant folds one scalar at a time (no final sigma or expansion of İ).
fn lower(text: &str) -> String {
    if text.is_ascii() {
        return text.to_ascii_lowercase();
    }
    text.chars()
        .map(|c| match c {
            'İ' => c,
            _ => c.to_lowercase().next().unwrap_or(c),
        })
        .collect()
}

// OrdinalIgnoreCase uses simple uppercase and excludes the non-ASCII aliases of I and S.
fn ordinal(c: char) -> char {
    match c {
        'ı' | 'ſ' => return c,
        // Greek iota subscripts have a single-codepoint uppercase form in the CLR.
        'ᾀ'..='ᾇ' | 'ᾐ'..='ᾗ' | 'ᾠ'..='ᾧ' => {
            return char::from_u32(c as u32 + 8).unwrap_or(c);
        }
        'ᾳ' | 'ῃ' | 'ῳ' => return char::from_u32(c as u32 + 9).unwrap_or(c),
        _ => {}
    }
    let mut upper = c.to_uppercase();
    let first = upper.next().unwrap_or(c);
    if upper.next().is_some() { c } else { first }
}

fn equals(a: &str, b: &str) -> bool {
    if a.is_ascii() && b.is_ascii() {
        a.eq_ignore_ascii_case(b)
    } else {
        a.chars().map(ordinal).eq(b.chars().map(ordinal))
    }
}

struct Address {
    text: String,
    units: Vec<u16>,
}

impl Address {
    fn new(raw: &str) -> Self {
        let text = lower(raw);
        let units = text.encode_utf16().collect();
        Self { text, units }
    }
}

enum Condition {
    Any,
    Never,
    Domain(String),
    Pattern(Vec<u16>),
}

impl Condition {
    fn new(address: &Option<String>, domain: &Option<String>, optional: bool) -> Self {
        if let Some(address) = present(address) {
            return Self::Pattern(lower(address).encode_utf16().collect());
        }
        let Some(domain) = present(domain) else {
            return if optional { Self::Any } else { Self::Never };
        };
        let mut pattern = lower(domain);
        if !pattern.contains(['*', '?']) {
            if !pattern.starts_with('@') {
                pattern.insert(0, '@');
            }
            return Self::Domain(pattern);
        }
        // A leading '*' already matches the local part in the original implementation.
        if !pattern.starts_with('*') {
            pattern = format!("*@{}", pattern.trim_start_matches('@'));
        }
        Self::Pattern(pattern.encode_utf16().collect())
    }

    fn matches(&self, address: &Address, dotted_i: bool) -> bool {
        match self {
            Self::Any => true,
            _ if address.text.is_empty() => false,
            Self::Never => false,
            Self::Domain(suffix) => {
                if address.text.is_ascii() && suffix.is_ascii() {
                    return address.text.ends_with(suffix);
                }
                let mut input = address.text.chars().rev().map(ordinal);
                suffix
                    .chars()
                    .rev()
                    .map(ordinal)
                    .all(|c| input.next() == Some(c))
            }
            Self::Pattern(pattern) => {
                // In .NET regexes '$' also accepts the position before a final LF.
                wildcard(pattern, &address.units, dotted_i)
                    || address
                        .units
                        .strip_suffix(&[10])
                        .is_some_and(|s| wildcard(pattern, s, dotted_i))
            }
        }
    }
}

// '?' consumes one UTF-16 code unit. Retry only the most recent '*' rather than
// expanding multiple wildcards into a potentially exponential regex.
fn wildcard(pattern: &[u16], text: &[u16], dotted_i: bool) -> bool {
    const STAR: u16 = b'*' as u16;
    const QUESTION: u16 = b'?' as u16;
    const LF: u16 = b'\n' as u16;
    const I: u16 = b'i' as u16;
    const DOTTED_I: u16 = 'İ' as u16;
    let (mut p, mut i) = (0, 0);
    let mut retry = None;
    while i < text.len() {
        match pattern.get(p).copied() {
            Some(STAR) => {
                p += 1;
                retry = Some((p, i));
            }
            Some(ch)
                if ch == text[i]
                    || (ch == QUESTION && text[i] != LF)
                    || (dotted_i && matches!((ch, text[i]), (I, DOTTED_I) | (DOTTED_I, I))) =>
            {
                p += 1;
                i += 1;
            }
            _ => {
                let Some((resume, start)) = retry else {
                    return false;
                };
                if text.get(start).is_none_or(|&ch| ch == LF) {
                    return false;
                }
                p = resume;
                i = start + 1;
                retry = Some((p, i));
            }
        }
    }
    pattern[p..].iter().all(|&c| c == STAR)
}

impl Request {
    fn decide(&self) -> Decision<'_> {
        let cfg = &self.config;
        let envelope = present(&self.envelope);
        let sender = if cfg.route_by_header_from {
            present(&self.from).or(envelope)
        } else {
            envelope
        };
        let route = cfg.enable_sender_based_routing && sender.is_some();
        let mut candidates = Vec::new();
        if let Some(raw) = sender {
            let address = Address::new(raw);
            for (index, rule) in cfg.routing_rules.iter().enumerate() {
                if rule.enabled
                    && Condition::new(&rule.sender_address, &rule.sender_domain, false)
                        .matches(&address, self.match_dotted_i)
                {
                    candidates.push((
                        index,
                        rule,
                        Condition::new(&rule.recipient_address, &rule.recipient_domain, true),
                    ));
                }
            }
        }

        let mut first = None;
        let mut routes = Vec::with_capacity(self.recipients.len());
        for recipient in &self.recipients {
            let address = Address::new(recipient.as_deref().unwrap_or(""));
            let local = cfg.bypass_local_recipients
                && address.text.rsplit_once('@').is_some_and(|(_, domain)| {
                    cfg.local_domains
                        .iter()
                        .flatten()
                        .any(|d| equals(domain, d))
                });
            let mut decision = Route {
                rule: -1,
                address_space: None,
                local: route && local,
            };
            if !local
                && let Some((index, rule, _)) = candidates
                    .iter()
                    .find(|(_, _, cond)| cond.matches(&address, self.match_dotted_i))
            {
                first.get_or_insert(*rule);
                if route {
                    decision.rule = *index as isize;
                    decision.address_space = present(&rule.connector_address_space);
                }
            }
            routes.push(decision);
        }

        // Even an all-local message may pick a sender-only alias. Do this after
        // evaluating every route, so rewriting P1 never affects the match.
        let first = first.or_else(|| {
            candidates
                .iter()
                .find(|(_, _, c)| matches!(c, Condition::Any))
                .map(|(_, r, _)| *r)
        });
        let (from, envelope) = match (sender, first.and_then(|r| present(&r.send_as_alias))) {
            (Some(sender), Some(alias)) => {
                let chosen = self.rule_alias(sender, alias);
                (chosen.clone(), chosen)
            }
            _ => {
                // Generic alias detection changes P2 only and favors Sender over From.
                let chosen = envelope
                    .filter(|_| cfg.enable_send_as_alias)
                    .and_then(|p1| {
                        [present(&self.sender), present(&self.from)]
                            .into_iter()
                            .flatten()
                            .find(|s| !equals(s, p1))
                    });
                (chosen.map(str::to_owned), None)
            }
        };
        Decision {
            from,
            envelope,
            routes,
        }
    }

    fn rule_alias(&self, sender: &str, alias: &str) -> Option<String> {
        let (replacement, domain) = if let Some(domain) = alias.strip_prefix('@') {
            let (local, _) = sender.split_once('@').filter(|(s, _)| !s.is_empty())?;
            (format!("{local}{alias}"), Some(domain))
        } else {
            (alias.to_owned(), alias.split_once('@').map(|(_, d)| d))
        };
        if self.config.validate_proxy_addresses
            && let Some(domain) = domain.filter(|d| !d.is_empty())
        {
            if let Some(from) = present(&self.from)
                && let Some((local, existing)) = from.rsplit_once('@')
                && !local.is_empty()
                && equals(&lower(existing), &lower(domain))
            {
                return Some(from.to_owned());
            }
            // Legacy behavior: suppress the rewrite, not delivery or routing.
            if self.config.block_if_no_alias {
                return None;
            }
        }
        Some(replacement)
    }
}

// System.Text.Json escapes supplementary characters even with relaxed escaping.
fn encode(decision: &Decision<'_>) -> Result<String, String> {
    let json = serde_json::to_string(decision).map_err(|e| e.to_string())?;
    if json.is_ascii() && !json.contains('\u{7F}') {
        return Ok(json);
    }
    let mut out = String::with_capacity(json.len());
    for c in json.chars() {
        if c.len_utf16() == 2
            || (!c.is_ascii() && c.is_whitespace())
            || matches!(c, '\u{7F}'..='\u{9F}' | '\u{E000}'..='\u{F8FF}' | '\u{FDD0}'..='\u{FDEF}' | '\u{FEFF}' | '\u{FFFE}' | '\u{FFFF}')
        {
            for unit in c.encode_utf16(&mut [0; 2]) {
                write!(out, "\\u{unit:04X}").map_err(|e| e.to_string())?;
            }
        } else {
            out.push(c);
        }
    }
    Ok(out)
}

/// The generated bridge transports a string argument and returns a string result.
pub fn evaluate(payload: Option<String>) -> Result<String, String> {
    let invalid = || "System.ArgumentException: Invalid routing payload".to_string();
    let text = payload.as_deref().ok_or_else(invalid)?;
    let request: Request = serde_json::from_str(text).map_err(|_| invalid())?;
    encode(&request.decide())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};

    fn evaluate_json(request: Value) -> Value {
        let response = evaluate(Some(request.to_string())).expect("valid input");
        serde_json::from_str(&response).expect("valid output")
    }

    #[test]
    fn one_alias_but_separate_routes_in_original_order() {
        let actual = evaluate_json(json!({
            "Envelope": "Sale+TEST@corp.test",
            "Recipients": ["u@corp.test", "a@vip.test", "a@other.test", "a@vip.test"],
            "Config": {
                "LocalDomains": ["CORP.TEST"],
                "RoutingRules": [
                    {"Enabled":false,"SenderAddress":"*", "ConnectorAddressSpace":"off"},
                    {"SenderAddress":"sale+*@CORP.TEST","RecipientDomain":"@vip.test",
                     "ConnectorAddressSpace":"secure", "SendAsAlias":"billing@alias.test"},
                    {"SenderDomain":"corp.test", "ConnectorAddressSpace":"relay", "SendAsAlias":"@else.test"}
                ]
            }
        }));
        assert_eq!(
            actual,
            json!({
                "From":"billing@alias.test","Envelope":"billing@alias.test",
                "Routes":[
                    {"Rule":-1,"AddressSpace":null,"Local":true},
                    {"Rule":1,"AddressSpace":"secure","Local":false},
                    {"Rule":2,"AddressSpace":"relay","Local":false},
                    {"Rule":1,"AddressSpace":"secure","Local":false}
                ]
            })
        );
    }

    #[test]
    fn address_precedes_domain_and_alias_only_match_stops_search() {
        let result = evaluate_json(json!({
            "Envelope":"user@corp", "Recipients":["t@outside"],
            "Config":{"EnableSendAsAlias":false, "RoutingRules":[
                {"SenderDomain":"corp", "SenderAddress":"other@corp"},
                {"SenderDomain":"corp", "RecipientDomain":"outside", "RecipientAddress":"no@outside"},
                {"SenderDomain":"corp", "SendAsAlias":"@alias", "SmartHost":"192.0.2.1"},
                {"SenderDomain":"corp", "ConnectorAddressSpace":"fallback"}
            ]}
        }));
        assert_eq!(
            result["Routes"][0],
            json!({"Rule":2, "AddressSpace":null, "Local":false})
        );
        assert_eq!(result["From"], "user@alias");
        assert_eq!(result["Envelope"], "user@alias");
    }

    #[test]
    fn header_fallback_and_validation_affect_alias_without_blocking_delivery() {
        let mut input = json!({
            "Envelope":"envelope@corp", "From":"custom@saLes", "Recipients":["receiver@test"],
            "Config":{"BlockIfNoAlias":true, "RouteByHeaderFrom":true,"RoutingRules":[
                {"SenderDomain":"sales","SendAsAlias":"alias@sales","ConnectorAddressSpace":"sales"},
                {"SenderDomain":"corp","SendAsAlias":"@sales","ConnectorAddressSpace":"relay"}
            ]}
        });
        let result = evaluate_json(input.clone());
        assert_eq!(result["Routes"][0]["Rule"], 0);
        assert_eq!(result["Envelope"], "custom@saLes");
        input["From"] = Value::Null;
        let result = evaluate_json(input.clone());
        assert_eq!(result["Routes"][0]["AddressSpace"], "relay");
        assert!(result["From"].is_null() && result["Envelope"].is_null());
        input["Config"]["ValidateProxyAddresses"] = json!(false);
        assert_eq!(evaluate_json(input)["Envelope"], "envelope@sales");
    }

    #[test]
    fn all_local_falls_back_to_sender_rule_even_when_routing_is_off() {
        let result = evaluate_json(json!({
            "Envelope":"User@corp", "Recipients":["one@corp"],
            "Config":{"EnableSenderBasedRouting":false,"LocalDomains":["corp"],"RoutingRules":[
                {"SenderDomain":"corp","RecipientAddress":"*","SendAsAlias":"@wrong"},
                {"SenderDomain":"corp","SendAsAlias":"@alias"}
            ]}
        }));
        assert_eq!(result["From"], "User@alias");
        assert_eq!(result["Envelope"], "User@alias");
        assert_eq!(
            result["Routes"][0],
            json!({"Rule":-1,"AddressSpace":null,"Local":false})
        );
    }

    #[test]
    fn generic_alias_prefers_sender_and_only_edits_from() {
        let mut input = json!({"Envelope":"User@corp","From":"from@alias", "Sender":"Sender@alias","Recipients":[],"Config":{}});
        let result = evaluate_json(input.clone());
        assert_eq!(result["From"], "Sender@alias");
        assert!(result["Envelope"].is_null());
        input["Sender"] = json!("user@CORP");
        assert_eq!(evaluate_json(input.clone())["From"], "from@alias");
        input["Envelope"] = Value::Null;
        assert!(evaluate_json(input)["From"].is_null());
    }

    #[test]
    fn wildcard_domains_and_utf16_match_the_clr() {
        for (domain, address, expected) in [
            ("*.corp.test", "x@corp.test", false),
            ("*.corp.test", "x@a.corp.test", true),
            ("?.corp.test", "x@ab.corp.test", false),
            ("@a*c.corp.test", "x@ac.corp.test", true),
            ("corp.test", "x@sub.corp.test", false),
            ("ПРИМЕР.РФ", "x@пример.рф", true),
        ] {
            let rule = Condition::new(&None, &Some(domain.to_owned()), false);
            assert_eq!(
                rule.matches(&Address::new(address), false),
                expected,
                "{domain}"
            );
        }
        for (pattern, address, expected) in [
            ("?@x", "😀@x", false),
            ("??@x", "😀@x", true),
            ("a.[]+@x", "a.[]+@x", true),
            ("a.[]+@x", "ax[]+@x", false),
            ("a*b**c*d", "abbbbbcd", true),
            (
                "*a*a*a*a*a*a*a*a*b",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                false,
            ),
            ("i@x", "İ@x", false),
            ("k@x", "K@x", true),
            ("s@x", "ſ@x", false),
        ] {
            let rule = Condition::new(&Some(pattern.to_owned()), &None, false);
            assert_eq!(
                rule.matches(&Address::new(address), false),
                expected,
                "{pattern}"
            );
        }
    }

    #[test]
    fn host_culture_changes_regex_comparisons_only() {
        let response = evaluate_json(json!({
            "MatchDottedI":true, "Envelope":"İ@corp", "Recipients":["x@İ.test"],
            "Config":{"RoutingRules":[
                {"SenderAddress":"i@corp","RecipientDomain":"i.test"},
                {"SenderAddress":"i@corp","RecipientAddress":"*@i.test"}
            ]}
        }));
        assert_eq!(response["Routes"][0]["Rule"], 1);
        assert!(equals("ᾀ@x", "ᾈ@x"));
        assert!(!equals("İ@x", "i@x"));
    }

    #[test]
    fn bridge_rejects_bad_requests_and_preserves_non_ascii_aliases() {
        for invalid in [
            None,
            Some("bad".to_owned()),
            Some(r#"{"Config":{}}"#.to_owned()),
        ] {
            assert_eq!(
                evaluate(invalid).unwrap_err(),
                "System.ArgumentException: Invalid routing payload"
            );
        }
        let request =
            json!({"Envelope":"mail@corp","From":"Мария@пример.рф","Recipients":[],"Config":{}});
        let answer = crate::call_json("Evaluate", &json!([request.to_string()]).to_string());
        let reply: Value = serde_json::from_str(&answer).unwrap();
        let decision: Value = serde_json::from_str(reply["ok"].as_str().unwrap()).unwrap();
        assert_eq!(decision["From"], "Мария@пример.рф");
    }
}
