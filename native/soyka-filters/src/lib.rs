//! C-ABI обёртка над adblock-rust для Сойки.
//!
//! Правила игры:
//! - движок не `Sync`, поэтому все вызовы должны идти с одного потока
//!   (в Сойке это поток WebView2, где и живёт обработчик запросов);
//! - снаружи торчат только `extern "C"` функции, каждая под `catch_unwind`,
//!   чтобы паника Rust не уронила браузер;
//! - строки, которые отдаём наружу, выделены через CString и освобождаются
//!   `soyka_string_free`.

use std::ffi::{c_char, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::ptr;

use adblock::lists::ParseOptions;
use dom_smoothie::Readability;
use adblock::request::Request;
use adblock::{Engine, FilterSet};

pub struct SoykaEngine {
    set: Option<FilterSet>,
    engine: Option<Engine>,
    last_redirect: CString,
    last_rewrite: CString,
    last_rule: CString,
}

impl SoykaEngine {
    fn new() -> Self {
        Self {
            set: Some(FilterSet::new(true)),
            engine: None,
            last_redirect: CString::new("").unwrap_or_default(),
            last_rewrite: CString::new("").unwrap_or_default(),
            last_rule: CString::new("").unwrap_or_default(),
        }
    }
}

fn empty_cstring() -> CString {
    CString::new("").unwrap_or_default()
}

unsafe fn str_from(ptr: *const c_char) -> String {
    if ptr.is_null() {
        return String::new();
    }
    CStr::from_ptr(ptr).to_string_lossy().into_owned()
}

/// Создать движок-заготовку. Возвращает указатель или null при панике.
#[no_mangle]
pub extern "C" fn soyka_engine_create() -> *mut SoykaEngine {
    catch_unwind(|| Box::into_raw(Box::new(SoykaEngine::new()))).unwrap_or(ptr::null_mut())
}

/// Добавить список фильтров (текст в UTF-8). Возвращает 0 при успехе.
#[no_mangle]
pub extern "C" fn soyka_engine_add_list(handle: *mut SoykaEngine, text: *const c_char) -> i32 {
    if handle.is_null() {
        return 2;
    }

    let result = catch_unwind(AssertUnwindSafe(|| {
        let engine = unsafe { &mut *handle };
        let Some(set) = engine.set.as_mut() else {
            return 3;
        };
        let list = unsafe { str_from(text) };
        if list.is_empty() {
            return 0;
        }
        let _ = set.add_filter_list(list, ParseOptions::default());
        0
    }));

    result.unwrap_or(4)
}

/// Собрать движок из добавленных списков. 0 — успех.
#[no_mangle]
pub extern "C" fn soyka_engine_build(handle: *mut SoykaEngine) -> i32 {
    if handle.is_null() {
        return 2;
    }

    catch_unwind(AssertUnwindSafe(|| {
        let engine = unsafe { &mut *handle };
        let Some(set) = engine.set.take() else {
            return 0;
        };
        engine.engine = Some(Engine::new_with_filter_set(set));
        0
    }))
    .unwrap_or(4)
}

/// Проверить сетевой запрос.
/// Возвращает битовую маску: 1 — блокировать, 2 — есть redirect, 4 — переписан URL.
/// Тело redirect и новый URL лежат в getter'ах.
#[no_mangle]
pub extern "C" fn soyka_engine_check(
    handle: *mut SoykaEngine,
    url: *const c_char,
    source_url: *const c_char,
    request_type: *const c_char,
    method: *const c_char,
) -> i32 {
    if handle.is_null() {
        return 0;
    }

    catch_unwind(AssertUnwindSafe(|| {
        let engine = unsafe { &mut *handle };
        let Some(inner) = engine.engine.as_ref() else {
            return 0;
        };

        let url = unsafe { str_from(url) };
        let source = unsafe { str_from(source_url) };
        let kind = unsafe { str_from(request_type) };
        let method = unsafe { str_from(method) };
        let method = if method.is_empty() { "GET".to_string() } else { method };

        let Ok(request) = Request::new(&url, &source, &kind, &method) else {
            return 0;
        };

        let result = inner.check_network_request(&request);
        let mut flags = 0i32;

        if result.should_block() {
            flags |= 1;
        }

        engine.last_redirect = match &result.redirect {
            Some(body) => CString::new(body.as_str()).unwrap_or_else(|_| empty_cstring()),
            None => empty_cstring(),
        };
        if !engine.last_redirect.as_bytes().is_empty() {
            flags |= 2;
        }

        let debug = result.filter.as_ref().or(result.exception.as_ref());
        engine.last_rule = match debug {
            Some(info) => CString::new(info.to_string()).unwrap_or_else(|_| empty_cstring()),
            None => empty_cstring(),
        };

        engine.last_rewrite = match &result.rewritten_url {
            Some(url) => CString::new(url.as_str()).unwrap_or_else(|_| empty_cstring()),
            None => empty_cstring(),
        };
        if !engine.last_rewrite.as_bytes().is_empty() {
            flags |= 4;
        }

        flags
    }))
    .unwrap_or(0)
}

#[no_mangle]
pub extern "C" fn soyka_engine_last_redirect(handle: *mut SoykaEngine) -> *const c_char {
    if handle.is_null() {
        return ptr::null();
    }
    let engine = unsafe { &*handle };
    engine.last_redirect.as_ptr()
}

#[no_mangle]
pub extern "C" fn soyka_engine_last_rule(handle: *mut SoykaEngine) -> *const c_char {
    if handle.is_null() {
        return ptr::null();
    }
    let engine = unsafe { &*handle };
    engine.last_rule.as_ptr()
}

#[no_mangle]
pub extern "C" fn soyka_engine_last_rewrite(handle: *mut SoykaEngine) -> *const c_char {
    if handle.is_null() {
        return ptr::null();
    }
    let engine = unsafe { &*handle };
    engine.last_rewrite.as_ptr()
}

/// Косметика для страницы: JSON вида {"css":"...","script":"..."}.
/// Результат освобождать через soyka_string_free.
#[no_mangle]
pub extern "C" fn soyka_engine_cosmetic(handle: *mut SoykaEngine, page_url: *const c_char) -> *mut c_char {
    if handle.is_null() {
        return ptr::null_mut();
    }

    let result = catch_unwind(AssertUnwindSafe(|| {
        let engine = unsafe { &*handle };
        let Some(inner) = engine.engine.as_ref() else {
            return ptr::null_mut();
        };

        let page_url = unsafe { str_from(page_url) };
        let resources = inner.url_cosmetic_resources(&page_url);

        let selectors: Vec<String> = resources.hide_selectors.iter().cloned().collect();
        let css = if selectors.is_empty() {
            String::new()
        } else {
            format!("{}{{display:none!important}}", selectors.join(","))
        };

        let script = resources.injected_script;

        let payload = serde_json::json!({ "css": css, "script": script }).to_string();
        CString::new(payload).map(|s| s.into_raw()).unwrap_or(ptr::null_mut())
    }));

    result.unwrap_or(ptr::null_mut())
}

/// Сериализованный движок: указатель на буфер + длина. Освобождать soyka_bytes_free.
#[no_mangle]
pub extern "C" fn soyka_engine_serialize(handle: *mut SoykaEngine, out_len: *mut usize) -> *mut u8 {
    if handle.is_null() || out_len.is_null() {
        return ptr::null_mut();
    }

    catch_unwind(AssertUnwindSafe(|| {
        let engine = unsafe { &*handle };
        let Some(inner) = engine.engine.as_ref() else {
            return ptr::null_mut();
        };

        let bytes = inner.serialize().into_boxed_slice();
        let len = bytes.len();
        let ptr = Box::into_raw(bytes) as *mut u8;
        unsafe { *out_len = len };
        ptr
    }))
    .unwrap_or(ptr::null_mut())
}

/// Загрузить движок из сериализованного буфера. 0 — успех.
#[no_mangle]
pub extern "C" fn soyka_engine_deserialize(handle: *mut SoykaEngine, bytes: *const u8, len: usize) -> i32 {
    if handle.is_null() || bytes.is_null() || len == 0 {
        return 2;
    }

    catch_unwind(AssertUnwindSafe(|| {
        let engine = unsafe { &mut *handle };
        let slice = unsafe { std::slice::from_raw_parts(bytes, len) };

        let mut inner = Engine::default();
        match inner.deserialize(slice) {
            Ok(()) => {
                engine.engine = Some(inner);
                0
            }
            Err(_) => 5,
        }
    }))
    .unwrap_or(4)
}

// ---------- режим чтения (dom_smoothie) ----------

fn json_error(message: &str) -> *mut c_char {
    let payload = serde_json::json!({ "ok": false, "error": message }).to_string();
    CString::new(payload).map(|s| s.into_raw()).unwrap_or(ptr::null_mut())
}

/// Вытащить статью из HTML страницы. Возвращает JSON {ok,title,html,byline}.
#[no_mangle]
pub extern "C" fn soyka_reader_extract(html: *const c_char, url: *const c_char) -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let html = unsafe { str_from(html) };
        if html.len() < 500 {
            return json_error("слишком мало разметки");
        }

        let url = unsafe { str_from(url) };
        let url_opt = if url.is_empty() { None } else { Some(url.as_str()) };

        let mut readability = match Readability::new(html, url_opt, None) {
            Ok(value) => value,
            Err(error) => return json_error(&error.to_string()),
        };

        match readability.parse() {
            Ok(article) => {
                let payload = serde_json::json!({
                    "ok": true,
                    "title": article.title,
                    "byline": article.byline.unwrap_or_default(),
                    "html": article.content.to_string(),
                })
                .to_string();

                CString::new(payload).map(|s| s.into_raw()).unwrap_or(ptr::null_mut())
            }
            Err(error) => json_error(&error.to_string()),
        }
    }));

    result.unwrap_or_else(|_| json_error("паника в читалке"))
}
#[no_mangle]
pub extern "C" fn soyka_string_free(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            drop(CString::from_raw(ptr));
        }
    }
}

#[no_mangle]
pub extern "C" fn soyka_bytes_free(ptr: *mut u8, len: usize) {
    if !ptr.is_null() && len > 0 {
        unsafe {
            let slice = std::ptr::slice_from_raw_parts_mut(ptr, len);
            drop(Box::from_raw(slice));
        }
    }
}

#[no_mangle]
pub extern "C" fn soyka_engine_free(handle: *mut SoykaEngine) {
    if !handle.is_null() {
        unsafe {
            drop(Box::from_raw(handle));
        }
    }
}
