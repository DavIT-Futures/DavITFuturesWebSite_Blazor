// Prywatne podstrony: odszyfrowanie w przeglądarce (Web Crypto).
// Format pliku (tools/zaszyfruj_prywatne.py): "DVT1" | iteracje (u32 BE) | sól (16) | IV (12) | AES-256-GCM(HTML).
// Klucz = PBKDF2-SHA256(login.toLowerCase() + "\n" + hasło). Bez poprawnych danych treści nie da się odczytać.
window.davitPrivate = (function () {
    const MAGIC = new TextEncoder().encode("DVT1");
    const keyName = url => "davit-private:" + url;
    const urls = {};

    async function load(url) {
        const res = await fetch(url, { cache: "no-cache" });
        if (!res.ok) throw new Error("HTTP " + res.status);
        const buf = new Uint8Array(await res.arrayBuffer());
        for (let i = 0; i < 4; i++) if (buf[i] !== MAGIC[i]) throw new Error("Zły format pliku");
        const iterations = new DataView(buf.buffer).getUint32(4);
        return { iterations, salt: buf.slice(8, 24), iv: buf.slice(24, 36), data: buf.slice(36) };
    }

    async function derive(file, login, password) {
        const base = await crypto.subtle.importKey("raw",
            new TextEncoder().encode(login.trim().toLowerCase() + "\n" + password), "PBKDF2", false, ["deriveBits"]);
        const bits = await crypto.subtle.deriveBits(
            { name: "PBKDF2", hash: "SHA-256", salt: file.salt, iterations: file.iterations }, base, 256);
        return new Uint8Array(bits);
    }

    async function decrypt(file, raw) {
        const key = await crypto.subtle.importKey("raw", raw, "AES-GCM", false, ["decrypt"]);
        const plain = await crypto.subtle.decrypt({ name: "AES-GCM", iv: file.iv, additionalData: MAGIC }, key, file.data);
        if (urls[file.url]) URL.revokeObjectURL(urls[file.url]);
        return urls[file.url] = URL.createObjectURL(new Blob([plain], { type: "text/html;charset=utf-8" }));
    }

    const toB64 = a => btoa(String.fromCharCode(...a));
    const fromB64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));

    return {
        // Zwraca adres blob: z odszyfrowaną stroną albo null przy złym loginie/haśle.
        async unlock(url, login, password, remember) {
            const file = await load(url);
            file.url = url;
            const raw = await derive(file, login, password);
            let blobUrl;
            try { blobUrl = await decrypt(file, raw); } catch { return null; }
            try {
                const store = remember ? localStorage : sessionStorage;
                store.setItem(keyName(url), toB64(raw));
            } catch { }
            return blobUrl;
        },
        // Próbuje otworzyć stronę kluczem zapamiętanym w tej przeglądarce.
        async tryRemembered(url) {
            let saved = null;
            try { saved = sessionStorage.getItem(keyName(url)) || localStorage.getItem(keyName(url)); } catch { }
            if (!saved) return null;
            try {
                const file = await load(url);
                file.url = url;
                return await decrypt(file, fromB64(saved));
            } catch {
                this.forget(url);
                return null;
            }
        },
        forget(url) {
            try { sessionStorage.removeItem(keyName(url)); localStorage.removeItem(keyName(url)); } catch { }
            if (urls[url]) { URL.revokeObjectURL(urls[url]); delete urls[url]; }
        }
    };
})();
