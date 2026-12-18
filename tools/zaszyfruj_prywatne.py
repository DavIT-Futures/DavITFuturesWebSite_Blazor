"""Szyfruje prywatną stronę (np. pamiątkę z wakacji) do pliku, który można bezpiecznie
wrzucić do publicznego repo i na GitHub Pages.

Strona jest składana w jeden plik HTML (zdjęcia i audio wklejone jako data:), a potem
szyfrowana AES-256-GCM kluczem z PBKDF2-SHA256(login + "\\n" + hasło). Odszyfrowuje ją
przeglądarka (wwwroot/js/private.js) po podaniu loginu i hasła na podstronie /wakacje.

Użycie:
  python3 -I tools/zaszyfruj_prywatne.py ŹRÓDŁO WYJŚCIE [--login LOGIN]
    ŹRÓDŁO  - katalog strony (z index.html, audio/, zdjecia/) albo pojedynczy plik .html
    WYJŚCIE - np. src/DavITFutures.Web/wwwroot/prywatne/wakacje-2026.bin
  Hasło: zmienna środowiskowa PRIVATE_PASSWORD albo pytanie w konsoli.
Wymaga: pip install cryptography
"""
import argparse, base64, getpass, mimetypes, os, pathlib, struct, sys
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.pbkdf2 import PBKDF2HMAC
from cryptography.hazmat.primitives import hashes

MAGIC = b"DVT1"
ITERATIONS = 600_000
ASSET_DIRS = ("audio", "zdjecia", "img")
mimetypes.add_type("audio/mp4", ".m4a")
mimetypes.add_type("image/webp", ".webp")


def bundle(src: pathlib.Path) -> bytes:
    """Zwraca jeden plik HTML z wklejonymi zasobami (ścieżki w cudzysłowach -> data:)."""
    if src.is_file():
        return src.read_bytes()
    html = (src / "index.html").read_text(encoding="utf-8")
    for d in ASSET_DIRS:
        for f in sorted((src / d).rglob("*")) if (src / d).is_dir() else []:
            if not f.is_file():
                continue
            rel = f.relative_to(src).as_posix()
            if rel not in html:
                continue
            mime = mimetypes.guess_type(f.name)[0] or "application/octet-stream"
            uri = f"data:{mime};base64," + base64.b64encode(f.read_bytes()).decode()
            for q in ('"', "'", "`", "("):
                close = ")" if q == "(" else q
                html = html.replace(f"{q}{rel}{close}", f"{q}{uri}{close}")
    return html.encode("utf-8")


def derive(login: str, password: str, salt: bytes, iterations: int) -> bytes:
    kdf = PBKDF2HMAC(algorithm=hashes.SHA256(), length=32, salt=salt, iterations=iterations)
    return kdf.derive(f"{login.strip().lower()}\n{password}".encode("utf-8"))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("zrodlo", type=pathlib.Path)
    ap.add_argument("wyjscie", type=pathlib.Path)
    ap.add_argument("--login", default="wakacje")
    a = ap.parse_args()

    password = os.environ.get("PRIVATE_PASSWORD") or getpass.getpass("Hasło: ")
    if len(password) < 12:
        sys.exit("Hasło musi mieć co najmniej 12 znaków (szyfrogram jest publiczny).")

    plain = bundle(a.zrodlo)
    salt, iv = os.urandom(16), os.urandom(12)
    key = derive(a.login, password, salt, ITERATIONS)
    ct = AESGCM(key).encrypt(iv, plain, MAGIC)
    a.wyjscie.parent.mkdir(parents=True, exist_ok=True)
    a.wyjscie.write_bytes(MAGIC + struct.pack(">I", ITERATIONS) + salt + iv + ct)
    print(f"{a.wyjscie}: {len(plain)} B jawnego HTML -> {a.wyjscie.stat().st_size} B szyfrogramu")


if __name__ == "__main__":
    main()
