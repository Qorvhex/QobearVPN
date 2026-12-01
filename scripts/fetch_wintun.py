#!/usr/bin/env python3
"""Download, SHA-256 verify, and extract pinned Wintun driver binary for Windows."""

import hashlib
import json
import os
import shutil
import sys
import urllib.request
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WINTUN_DIR = os.path.join(ROOT, "third_party", "wintun")
LOCK_PATH = os.path.join(WINTUN_DIR, "source-lock.json")


def sha256_file(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def download(url: str, dest: str) -> None:
    tmp = dest + ".part"
    req = urllib.request.Request(url, headers={"User-Agent": "QobearVPN-DepFetcher/1.0"})
    with urllib.request.urlopen(req, timeout=120) as resp, open(tmp, "wb") as out:
        shutil.copyfileobj(resp, out)
    os.replace(tmp, dest)


def extract_zip(archive_path: str, dest_dir: str) -> None:
    with zipfile.ZipFile(archive_path, "r") as zf:
        for member in zf.infolist():
            norm = os.path.normpath(member.filename)
            if norm.startswith("..") or os.path.isabs(norm):
                raise RuntimeError(f"Unsafe zip entry path: {member.filename}")
        zf.extractall(dest_dir)


def main() -> int:
    with open(LOCK_PATH, "r", encoding="utf-8") as f:
        lock = json.load(f)

    expected = lock["sha256"].lower()
    archive_path = os.path.join(WINTUN_DIR, lock["archive"])
    target_dir = os.path.join(WINTUN_DIR, lock["dir"])
    dll_path = os.path.join(target_dir, "bin", "amd64", "wintun.dll")

    if os.path.exists(archive_path):
        actual = sha256_file(archive_path)
        if actual != expected:
            print("[Wintun] Cached archive checksum mismatch, re-downloading...")
            os.remove(archive_path)

    if not os.path.exists(archive_path):
        print(f"[Wintun] Downloading {lock['url']} ...")
        download(lock["url"], archive_path)
        actual = sha256_file(archive_path)
        if actual != expected:
            os.remove(archive_path)
            raise RuntimeError(f"[Wintun] SHA-256 mismatch: expected {expected}, got {actual}")
    else:
        print(f"[Wintun] Verified cached archive ({expected[:12]}...)")

    if not os.path.exists(dll_path):
        if os.path.exists(target_dir):
            shutil.rmtree(target_dir)
        extract_zip(archive_path, WINTUN_DIR)

    if not os.path.exists(dll_path):
        raise RuntimeError(f"Missing required Wintun DLL after extraction: {dll_path}")

    print(f"Wintun {lock['version']} verified and ready ({dll_path}).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
