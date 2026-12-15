using System.Text.Json;

namespace Tern.Desktop.Views;

internal static class BrowserReadingPage
{
    private const string HtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    // Parse in an inert document. URLs are rewritten before any element enters the live document.
    // The response's CSP and WebView2 request handler independently enforce the same resource boundary.
    internal static string Prepare(string markup, bool showEmptyAnchorNames) => $$"""
        (() => {
          const parsed = new DOMParser().parseFromString({{JsonSerializer.Serialize(markup)}}, 'text/html');
          const root = parsed.documentElement;
          const images = [];
          const imageNumbers = new Map();
          function imageUrl(value) {
            if (!imageNumbers.has(value)) { imageNumbers.set(value, images.length); images.push(value); }
            return '/image/' + imageNumbers.get(value);
          }
          for (const element of root.querySelectorAll('object')) element.replaceWith(...element.childNodes);
          for (const element of root.querySelectorAll('script,iframe,frame,frameset,embed,portal,fencedframe,meta[http-equiv]'))
            element.remove();
          for (const element of root.querySelectorAll('base,link')) {
            element.removeAttribute('href');
            element.removeAttribute('imagesrcset');
            element.removeAttribute('rel');
          }
          for (const el of [root, ...root.querySelectorAll('*')]) {
            for (const attr of Array.from(el.attributes)) {
              if (attr.localName.startsWith('on') || ['srcdoc','action','formaction','ping','autofocus','is','target','download','data-tern-line'].includes(attr.localName))
                el.removeAttributeNode(attr);
            }
            const tag = el.localName.toLowerCase();
            if ({{JsonSerializer.Serialize(showEmptyAnchorNames)}} && tag === 'a' && el.namespaceURI === {{JsonSerializer.Serialize(HtmlNamespace)}}
                && !el.hasAttribute('href') && !el.childElementCount && !el.textContent.trim()) {
              const name = el.id || el.getAttribute('name');
              if (name) {
                const label = parsed.createElement('span');
                label.className = 'tern-anchor-label';
                label.textContent = '#' + name;
                el.append(label);
              }
            }
            if ((tag === 'a' || tag === 'area') && el.hasAttribute('href')) {
              const href = el.getAttribute('href');
              el.setAttribute('href', href.startsWith('#') ? '/fragment?' + encodeURIComponent(href.slice(1)) : '/link?' + encodeURIComponent(href));
            }
            if ((tag === 'img' || (tag === 'input' && el.type === 'image')) && el.hasAttribute('src'))
              el.setAttribute('src', imageUrl(el.getAttribute('src')));
            if (tag === 'video' && el.hasAttribute('poster')) el.setAttribute('poster', imageUrl(el.getAttribute('poster')));
            if (tag === 'image' && el.namespaceURI === {{JsonSerializer.Serialize(SvgNamespace)}}) {
              for (const attr of Array.from(el.attributes))
                if (attr.localName === 'href' && !attr.value.startsWith('#')) attr.value = imageUrl(attr.value);
            }
            if ((tag === 'img' || tag === 'source') && el.hasAttribute('srcset')) {
              const candidates = el.getAttribute('srcset').matchAll(/(?:^|,)[\t\n\f\r ]*((?:data:[^\s]+?|[^,\s]+))([\t\n\f\r ]+[^,]*)?(?=,|$)/gi);
              el.setAttribute('srcset', Array.from(candidates, m => imageUrl(m[1]) + (m[2] || '')).join(', '));
            }
            if (tag === 'input' && ['file','password'].includes(el.type)) el.disabled = true;
          }
          window.__ternShow = () => {
            const style = document.createElement('style');
            style.id = 'tern-reading-defaults';
            style.textContent = `
              :where(html){color-scheme:light dark}
              :where(body){font:1rem/1.5 system-ui,sans-serif;margin:1.5rem;padding-inline:1rem;overflow-wrap:break-word}
              :where(h1,h2,h3,h4,h5,h6){line-height:1.25;text-wrap:pretty}
              :where(h1,h2){padding-block-end:.25em;border-bottom:1px solid light-dark(#c5ceda,#485366)}
              :where(a:any-link){color:light-dark(#17599e,#a9ccff);text-underline-offset:.12em}
              .tern-anchor-label{display:inline-block;font:0.85em/1.5 ui-monospace,Consolas,monospace;padding:0 .4em;margin:.12em .15em .12em 0;border-radius:.3em;background:light-dark(#eef2f6,#2b3441);color:light-dark(#33465c,#cedbed);max-width:100%;overflow-wrap:anywhere}
              :where(img,svg){max-width:100%}
              :where(pre){overflow:auto;background:light-dark(#f3f5f8,#20252e);border-radius:.35em;padding:.75em}
              :where(table){border-collapse:collapse}
              :where(th,td){border:1px solid light-dark(#a6adbb,#687484);padding:.35em .65em}
              :where(th){background:light-dark(#eef1f5,#303641)}
              :where(blockquote){margin-inline:0;padding-inline-start:1em;border-inline-start:3px solid GrayText}
            `;
            parsed.head.prepend(style);
            document.replaceChild(document.importNode(root, true), document.documentElement);
            const markers = [];
            const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_COMMENT);
            for (let n; (n = walker.nextNode());) {
              const match = /^tern-source:(\d+)$/.exec(n.data);
              if (!match) continue;
              const element = n.nextElementSibling;
              if (element) markers.push({line: Number(match[1]), element});
            }
            window.__ternLine = line => {
              const target = markers.findLast(m => m.line <= line);
              if (line > 1 && target) target.element.scrollIntoView(); else window.scrollTo(0,0);
            };
            let indicator, jumpY;
            window.__ternClearMark = () => indicator?.remove();
            const targetOf = id => document.getElementById(id) ||
              Array.from(document.getElementsByName(id)).find(el => el.localName === 'a');
            function mark(target) {
              indicator?.remove();
              const rect = target.getBoundingClientRect();
              const bar = indicator = document.createElement('span');
              bar.setAttribute('aria-hidden', 'true');
              bar.className = 'tern-fragment-indicator';
              Object.assign(bar.style, {position:'absolute', pointerEvents:'none', zIndex:'2147483647',
                left:Math.max(0, rect.left + scrollX - 9) + 'px', top:(rect.top + scrollY) + 'px',
                width:'3px', height:Math.max(18, Math.min(42, rect.height)) + 'px',
                background:'light-dark(#2268ae,#9fcaff)', borderRadius:'2px'});
              document.documentElement.append(bar);
              window.chrome.webview.postMessage("marker");
            }
            window.__ternMark = id => {
              const target = targetOf(id);
              if (target) mark(target);
            };
            window.__ternJump = id => {
              const target = targetOf(id);
              if (target) {
                for (let parent = target.parentElement; parent; parent = parent.parentElement)
                  if (parent.localName === 'details') parent.open = true;
                target.scrollIntoView();
                jumpY = scrollY;
                mark(target);
              }
              window.chrome.webview.postMessage((target ? 'found:' : 'missing:') + id);
              return !!target;
            };
            let queued = false;
            addEventListener('scroll', () => {
              if (queued) return;
              queued = true;
              requestAnimationFrame(() => {
                queued = false;
                if (scrollY === jumpY) return;
                jumpY = undefined;
                const m = markers.findLast(m => m.element.getBoundingClientRect().top <= 2);
                window.chrome.webview.postMessage(m?.line || 1);
              });
            }, {passive:true});
            delete window.__ternShow;
            return true;
          };
          return images;
        })()
        """;
}
