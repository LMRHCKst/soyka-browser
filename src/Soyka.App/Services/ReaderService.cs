using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Soyka.Services;

/// <summary>Вытаскивает текст статьи со страницы и отдаёт его в режим чтения.</summary>
public static class ReaderService
{
    [DllImport("soyka_filters", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr soyka_reader_extract(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string html,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string url);

    [DllImport("soyka_filters", CallingConvention = CallingConvention.Cdecl)]
    private static extern void soyka_string_free(IntPtr pointer);

    /// <summary>Читалка на dom_smoothie; null — если dll нет, тогда работает старый JS-путь.</summary>
    private static Result? TryNative(string html, string url)
    {
        try
        {
            var pointer = soyka_reader_extract(html, url ?? "");
            if (pointer == IntPtr.Zero) return null;
            try
            {
                var json = Marshal.PtrToStringUTF8(pointer);
                if (string.IsNullOrWhiteSpace(json)) return null;

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                    return null;

                var title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var content = root.TryGetProperty("html", out var h) ? h.GetString() ?? "" : "";
                if (content.Length < 200) return null;
                Soyka.App.Log("reader: native dom_smoothie, " + content.Length + " символов");
                return new Result(true, title, content, url ?? "", "");
            }
            finally
            {
                soyka_string_free(pointer);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return null;
        }
    }
    private const string ExtractScript = """
        (() => {
          const esc = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
          const attr = (s) => s.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

          const pick = () => {
            const candidates = [
              document.querySelector('#mw-content-text'),
              document.querySelector('.mw-parser-output'),
              document.querySelector('article'),
              document.querySelector('[role=main]'),
              document.querySelector('main'),
              document.querySelector('.post'),
              document.querySelector('.article'),
              document.querySelector('.entry-content'),
              document.body
            ];
            let best = null, bestLen = 0;
            for (const el of candidates) {
              if (!el) continue;
              const len = (el.innerText || '').length;
              if (len > bestLen) { best = el; bestLen = len; }
            }
            return { el: best, len: bestLen };
          };

          const { el, len } = pick();
          if (!el || len < 200) return JSON.stringify({ ok: false, reason: 'мало текста' });

          const nodes = [...el.querySelectorAll('h2,h3,h4,p,li,blockquote,pre,img')];
          let out = '';

          for (const node of nodes) {
            const tag = node.tagName.toLowerCase();

            if (tag === 'img') {
              const src = node.currentSrc || node.src || '';
              if (!src.startsWith('http')) continue;
              try {
                const parsed = new URL(src);
                if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') continue;
              } catch { continue; }
              const w = node.naturalWidth || 0;
              if (w < 300) continue;
              out += '<p><img src="' + attr(src) + '" loading="lazy"></p>';
              continue;
            }

            const text = (node.innerText || '').replace(/\s+/g, ' ').trim();
            if (text.length < 2) continue;
            if (node.closest('nav, aside, header, footer, .infobox, .navbox, .interlanguage, #p-lang, .vector, .reference, .mw-editsection, .mw-jump-link, .noprint, .metadata, .sidebar, .catlinks')) continue;

            const density = (() => {
              const total = (node.innerText || '').length || 1;
              let links = 0;
              node.querySelectorAll('a').forEach(a => links += (a.innerText || '').length);
              return links / total;
            })();
            if (density > 0.5) continue;

            if (tag === 'h2') out += '<h2>' + esc(text) + '</h2>';
            else if (tag === 'h3' || tag === 'h4') out += '<h3>' + esc(text) + '</h3>';
            else if (tag === 'blockquote') out += '<blockquote>' + esc(text) + '</blockquote>';
            else if (tag === 'pre') out += '<pre>' + esc(text) + '</pre>';
            else if (tag === 'li') out += '<p>• ' + esc(text) + '</p>';
            else out += '<p>' + esc(text) + '</p>';
          }

          let title = (document.querySelector('h1')?.innerText || document.title || '').trim();
          title = title.split('—')[0].split('|')[0].trim();

          return JSON.stringify({
            ok: out.length > 200,
            reason: out.length > 200 ? '' : 'не нашлось связного текста',
            title,
            html: out.slice(0, 400000),
            source: location.href
          });
        })()
        """;

    public sealed record Result(bool Ok, string Title, string Html, string Source, string Reason);

    public static async Task<Result> ExtractAsync(CoreWebView2 core)
    {
        try
        {
            var rawHtml = await core.ExecuteScriptAsync("document.documentElement ? document.documentElement.outerHTML : ''");
            var pageHtml = JsonSerializer.Deserialize<string>(rawHtml) ?? "";
            if (pageHtml.Length > 300)
            {
                var native = TryNative(pageHtml, core.Source);
                if (native is not null) return native;
            }
        }
        catch
        {
            // переходим на JS-путь
        }

        var raw = await core.ExecuteScriptAsync(ExtractScript);
        if (string.IsNullOrWhiteSpace(raw) || raw == "null")
            return new Result(false, "", "", "", "страница не отдала текст");

        var inner = JsonSerializer.Deserialize<string>(raw) ?? "";
        if (string.IsNullOrWhiteSpace(inner))
            return new Result(false, "", "", "", "пустой ответ");

        using var doc = JsonDocument.Parse(inner);
        var root = doc.RootElement;

        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            var reason = root.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
            return new Result(false, "", "", "", string.IsNullOrEmpty(reason) ? "нечего читать" : reason);
        }

        var title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
        var html = root.TryGetProperty("html", out var h) ? h.GetString() ?? "" : "";
        var source = root.TryGetProperty("source", out var s) ? s.GetString() ?? "" : "";
        return new Result(true, title, html, source, "");
    }
}