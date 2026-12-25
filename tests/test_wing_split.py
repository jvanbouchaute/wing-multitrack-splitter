import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
EXE = str(REPO_ROOT / "wing-split.exe")
SETUP_EXE = str(REPO_ROOT / "dist" / "WingMultitrackSplitter-Setup.exe")
VERSION_FILE = REPO_ROOT / "VERSION"


def expected_version() -> str:
    env_ver = os.environ.get("BUILD_VERSION", "").strip().lstrip("vV")
    if env_ver:
        return env_ver
    return VERSION_FILE.read_text(encoding="utf-8").strip().lstrip("vV")


def sample_24bit_value(global_frame: int, ch: int) -> int:
    """Deterministic signed 24-bit sample per (frame, channel), silent on ch 18..29 (1-based 19..30)."""
    if 18 <= ch <= 29:
        return 0
    raw = ((global_frame * (1009 + ch * 313) + ch * 7919) % 16_000_001) - 8_000_000
    return (ch + 1) if raw == 0 else raw


def write_wing_take_wav(path: str, channels: int, sample_rate: int, start_frame: int, num_frames: int):
    block_align = channels * 4
    byte_rate = sample_rate * block_align
    data_bytes = num_frames * block_align
    junk_len = 0x8000 - 52
    riff_size = 4 + 24 + (8 + junk_len) + (8 + data_bytes)

    with open(path, "wb") as f:
        f.write(b"RIFF")
        f.write(struct.pack("<I", riff_size))
        f.write(b"WAVE")
        f.write(b"fmt ")
        f.write(struct.pack("<IHHIIHH", 16, 1, channels, sample_rate, byte_rate, block_align, 32))
        f.write(b"JUNK")
        f.write(struct.pack("<I", junk_len))
        f.write(b"\x00" * junk_len)
        f.write(b"data")
        f.write(struct.pack("<I", data_bytes))
        assert f.tell() == 0x8000

        buf = bytearray(data_bytes)
        pos = 0
        for fr in range(num_frames):
            gf = start_frame + fr
            for ch in range(channels):
                s32 = sample_24bit_value(gf, ch) << 8
                struct.pack_into("<i", buf, pos, s32)
                pos += 4
        f.write(buf)


def write_selog_bin(path: str, session_id: int, channels: int, sample_rate: int, take_frames: list, markers: list, user_name: str):
    buf = bytearray(2048)
    total_frames = sum(take_frames)
    struct.pack_into(
        "<IIIIIII",
        buf,
        0,
        session_id,
        channels,
        sample_rate,
        session_id,
        len(take_frames),
        len(markers),
        total_frames,
    )
    for i, tf in enumerate(take_frames):
        struct.pack_into("<I", buf, 28 + i * 4, tf * channels)
    for i, mp in enumerate(markers):
        struct.pack_into("<I", buf, 1052 + i * 4, mp)
    name_bytes = user_name.encode("utf-8")[:19]
    buf[1552:1552 + len(name_bytes)] = name_bytes
    with open(path, "wb") as f:
        f.write(buf)


def parse_exported_wav(path: str) -> dict:
    with open(path, "rb") as f:
        raw = f.read()
    assert raw[:4] == b"RIFF" and raw[8:12] == b"WAVE", f"Invalid RIFF header in {path}"
    riff_size = struct.unpack_from("<I", raw, 4)[0]
    assert riff_size == len(raw) - 8, f"RIFF size mismatch in {path}: {riff_size} != {len(raw) - 8}"

    chunks = {}
    pos = 12
    while pos < len(raw):
        cid = raw[pos:pos + 4].decode("ascii")
        csize = struct.unpack_from("<I", raw, pos + 4)[0]
        chunks[cid] = raw[pos + 8:pos + 8 + csize]
        pos += 8 + csize + (csize & 1)
    assert pos == len(raw), f"Chunk walk mismatch ({pos} != {len(raw)})"
    return chunks


def test_version():
    ver = expected_version()
    out = subprocess.check_output([EXE, "--version"], text=True).strip()
    assert out == f"wing-split v{ver}", f"Expected 'wing-split v{ver}', got '{out}'"
    print(f"[PASS] CLI --version matches expected v{ver}")


def test_splitter():
    tmp = tempfile.mkdtemp(prefix="wing_split_ci_")
    try:
        xlive_dir = os.path.join(tmp, "X_LIVE")
        sess_dir = os.path.join(xlive_dir, "5C7D85F1")
        os.makedirs(sess_dir)

        channels = 32
        sample_rate = 48000
        take_frames = [1500, 1200, 801]  # odd total (3501) tests 24-bit RIFF even-byte padding
        total_frames = sum(take_frames)
        markers = [0, 1500, 2900]

        cur = 0
        for idx, tf in enumerate(take_frames, start=1):
            write_wing_take_wav(os.path.join(sess_dir, f"{idx:08X}.WAV"), channels, sample_rate, cur, tf)
            cur += tf

        write_selog_bin(os.path.join(sess_dir, "SE_LOG.BIN"), 0x5C7D85F1, channels, sample_rate, take_frames, markers, "AB-260627-ZAFFELARE")

        # Realistic WING Edit .snap testing:
        # - Source-named inputs (LCL 1..2) even when a shifted CH strip has clink=True with dormant old ch.name!
        # - USR signal tap -> CH with clink=False
        # - Stereo source pair (LCL 7 & 8, mode="ST") -> _L / _R
        # - Virtual soundcheck altgrp="CRD" fallback when CRD output not present for slot 5
        # - Explicit CRD OFF slot (25..30)
        # - Stereo Main bus L/R (31..32)
        snap_data = {
            "type": "snapshot.10",
            "creator_model": "wing-rack",
            "ae_data": {
                "io": {
                    "in": {
                        "LCL": {
                            "1": {"mode": "M", "name": "KICK"},
                            "2": {"mode": "M", "name": "SNARE"},
                            "7": {"mode": "ST", "name": "OH"},
                            "8": {"mode": "ST", "name": "OH"},
                        },
                        "A": {
                            "4": {"mode": "M", "name": "BASS DI"}
                        },
                        "USR": {
                            "1": {"name": "", "user": {"grp": "CH", "in": 3}}
                        },
                    },
                    "out": {
                        "CRD": {
                            "1": {"grp": "LCL", "in": 1},
                            "2": {"grp": "LCL", "in": 2},
                            "3": {"grp": "USR", "in": 1},
                            "4": {"grp": "A", "in": 4},
                            "7": {"grp": "LCL", "in": 7},
                            "8": {"grp": "LCL", "in": 8},
                            "25": {"grp": "OFF", "in": 1},
                            "31": {"grp": "MAIN", "in": 1},
                            "32": {"grp": "MAIN", "in": 2},
                        }
                    },
                },
                "ch": {
                    # Dormant clink=True name "WRONG-STALE" must be ignored in favor of LCL 1 = KICK!
                    "2": {"name": "WRONG-STALE", "clink": True, "in": {"conn": {"grp": "LCL", "in": 1}}},
                    "3": {"name": "LEAD VOX", "clink": False, "in": {"conn": {"grp": "LCL", "in": 3}}},
                    "5": {"name": "ELEC GTR", "clink": False, "in": {"conn": {"grp": "LCL", "in": 5, "altgrp": "CRD", "altin": 5}}},
                },
                "main": {
                    "1": {"name": "FOH MIX"}
                },
            },
        }
        with open(os.path.join(xlive_dir, "ShowSetup.snap"), "w", encoding="utf-8") as sf:
            json.dump(snap_data, sf)

        out_all = os.path.join(tmp, "out_all")
        subprocess.run([EXE, sess_dir, "-o", out_all], check=True)

        wav_files = sorted(f for f in os.listdir(out_all) if f.lower().endswith(".wav"))
        assert len(wav_files) == 32
        assert wav_files[0] == "01_KICK.wav", f"Got {wav_files[0]}"
        assert wav_files[1] == "02_SNARE.wav", f"Got {wav_files[1]}"
        assert wav_files[2] == "03_LEAD VOX.wav", f"Got {wav_files[2]}"
        assert wav_files[3] == "04_BASS DI.wav", f"Got {wav_files[3]}"
        assert wav_files[4] == "05_ELEC GTR.wav", f"Got {wav_files[4]}"
        assert wav_files[6] == "07_OH_L.wav", f"Got {wav_files[6]}"
        assert wav_files[7] == "08_OH_R.wav", f"Got {wav_files[7]}"
        assert wav_files[24] == "25_Track25.wav", f"Got {wav_files[24]}"
        assert wav_files[30] == "31_FOH MIX_L.wav", f"Got {wav_files[30]}"
        assert wav_files[31] == "32_FOH MIX_R.wav", f"Got {wav_files[31]}"

        assert os.path.exists(os.path.join(out_all, "markers.csv"))

        for ch_idx, fname in enumerate(wav_files):
            chunks = parse_exported_wav(os.path.join(out_all, fname))
            assert chunks["bext"][320:330] == b"2026-03-29"
            assert chunks["bext"][330:338] == b"16:47:34"
            assert struct.unpack_from("<Q", chunks["bext"], 338)[0] == 0
            assert struct.unpack_from("<I", chunks["cue "], 0)[0] == 3

            pcm = chunks["data"]
            assert len(pcm) == total_frames * 3
            for fr in range(total_frames):
                b0, b1, b2 = pcm[fr * 3], pcm[fr * 3 + 1], pcm[fr * 3 + 2]
                val = b0 | (b1 << 8) | (struct.unpack("b", bytes([b2]))[0] << 16)
                assert val == sample_24bit_value(fr, ch_idx)

        print("[PASS] Multi-take stitching, WING Edit .snap clink/stereo resolution, BWF cues, and 24-bit sample integrity verified")

        # --skip-silent test
        out_active = os.path.join(tmp, "out_active")
        subprocess.run([EXE, sess_dir, "-o", out_active, "--skip-silent"], check=True)
        active_files = sorted(f for f in os.listdir(out_active) if f.lower().endswith(".wav"))
        assert len(active_files) == 20
        print("[PASS] --skip-silent mode verified")

        # Fallback without SE_LOG.BIN + 32-bit PCM mode
        os.remove(os.path.join(sess_dir, "SE_LOG.BIN"))
        out_32 = os.path.join(tmp, "out_32")
        subprocess.run([EXE, os.path.join(sess_dir, "00000001.WAV"), "-o", out_32, "--bits", "32"], check=True)
        files_32 = sorted(f for f in os.listdir(out_32) if f.lower().endswith(".wav"))
        assert len(files_32) == 32
        assert len(parse_exported_wav(os.path.join(out_32, files_32[0]))["data"]) == total_frames * 4
        print("[PASS] Missing SE_LOG.BIN fallback and 32-bit PCM mode verified")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def test_installer():
    import winreg

    ver = expected_version()
    inst_dir = tempfile.mkdtemp(prefix="wing_setup_ci_")
    shutil.rmtree(inst_dir, ignore_errors=True)

    subprocess.run([SETUP_EXE, "--silent", "--dir", inst_dir], check=True)
    assert os.path.exists(os.path.join(inst_dir, "wing-split.exe"))
    assert os.path.exists(os.path.join(inst_dir, "uninstall.exe"))
    assert os.path.exists(os.path.join(inst_dir, "README.md"))

    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WingMultitrackSplitter") as k:
        reg_ver, _ = winreg.QueryValueEx(k, "DisplayVersion")
        assert reg_ver == ver, f"Registry DisplayVersion '{reg_ver}' != '{ver}'"

    subprocess.run([os.path.join(inst_dir, "uninstall.exe"), "--silent"], check=True)
    for _ in range(10):
        if not os.path.exists(inst_dir):
            break
        time.sleep(0.5)
    assert not os.path.exists(inst_dir), f"Uninstaller did not remove {inst_dir}"
    print(f"[PASS] Setup.exe silent install, Windows Installed Apps v{ver} registry check, and uninstall self-cleanup verified")


def test_security_hardening():
    tmp = tempfile.mkdtemp(prefix="wing_sec_ci_")
    try:
        # 1. Path traversal, reserved Windows device names, & oversized strings in .snap + SE_LOG.BIN
        sess_dir = os.path.join(tmp, "5C7D85F1")
        os.makedirs(sess_dir)
        write_wing_take_wav(os.path.join(sess_dir, "00000001.WAV"), 8, 48000, 0, 128)
        write_selog_bin(os.path.join(sess_dir, "SE_LOG.BIN"), 0x5C7D85F1, 8, 48000, [128], [], r"..\..\evil_dir")

        malicious_snap = {
            "ae_data": {
                "io": {
                    "in": {
                        "LCL": {
                            "1": {"mode": "M", "name": r"..\..\..\Windows\System32\pwn"},
                            "2": {"mode": "M", "name": "../../etc/passwd"},
                            "3": {"mode": "M", "name": "..."},
                            "4": {"mode": "M", "name": "CON"},
                            "5": {"mode": "M", "name": "A" * 5000},
                        }
                    },
                    "out": {
                        "CRD": {
                            "1": {"grp": "LCL", "in": 1},
                            "2": {"grp": "LCL", "in": 2},
                            "3": {"grp": "LCL", "in": 3},
                            "4": {"grp": "LCL", "in": 4},
                            "5": {"grp": "LCL", "in": 5},
                        }
                    },
                }
            }
        }
        snap_path = os.path.join(sess_dir, "malicious.snap")
        with open(snap_path, "w", encoding="utf-8") as sf:
            json.dump(malicious_snap, sf)

        out_sec = os.path.join(tmp, "safe_out")
        subprocess.run([EXE, sess_dir, "-o", out_sec, "--no-number-prefix"], check=True)
        out_files = sorted(os.listdir(out_sec))
        assert len(out_files) == 8
        # Verify zero files escaped safe_out and reserved/oversized names were neutralized
        for fn in out_files:
            full = os.path.realpath(os.path.join(out_sec, fn))
            assert full.startswith(os.path.realpath(out_sec) + os.sep), f"Path escaped output dir: {full}"
            assert len(fn) <= 95, f"Oversized filename was not capped: {len(fn)}"
        assert "_CON.wav" in out_files, f"Windows reserved device name CON was not neutralized: {out_files}"

        # 2. Deeply nested JSON recursion bomb (200 levels) -> must NOT trigger StackOverflowException
        deep_json = ("{\"a\":" * 200) + "1" + ("}" * 200)
        with open(snap_path, "w", encoding="utf-8") as sf:
            sf.write(deep_json)
        out_deep = os.path.join(tmp, "deep_out")
        res_deep = subprocess.run([EXE, sess_dir, "-o", out_deep], capture_output=True, text=True)
        assert res_deep.returncode == 0, f"Deep JSON caused crash: {res_deep.stderr}\n{res_deep.stdout}"
        assert "Warning: Could not parse .snap file" in res_deep.stdout

        # 3. Truncated / corrupt SE_LOG.BIN & oversized fmt WAV chunk -> clean error exit (non-zero, no crash)
        bad_dir = os.path.join(tmp, "bad_sess")
        os.makedirs(bad_dir)
        with open(os.path.join(bad_dir, "SE_LOG.BIN"), "wb") as bf:
            bf.write(b"\x00" * 64)  # Too small (<1052)
        res_bad_log = subprocess.run([EXE, bad_dir, "-o", os.path.join(tmp, "bad_out")], capture_output=True, text=True)
        assert res_bad_log.returncode != 0 and "too small" in res_bad_log.stdout.lower()

        bad_wav = os.path.join(tmp, "corrupt.wav")
        with open(bad_wav, "wb") as wf:
            # RIFF header with fmt chunk claiming 0x7FFFFFFF bytes on a 48-byte file
            wf.write(b"RIFF\x28\x00\x00\x00WAVEfmt \xff\xff\xff\x7f" + b"\x00" * 28)
        res_bad_wav = subprocess.run([EXE, bad_wav, "-o", os.path.join(tmp, "bad_wav_out")], capture_output=True, text=True)
        assert res_bad_wav.returncode != 0 and "fmt chunk" in res_bad_wav.stdout.lower()

        # 4. Binary-corrupted .snap in session folder must be skipped in favor of valid .snap in parent folder
        parent_snap_dir = os.path.join(tmp, "corrupt_snap_test")
        child_sess_dir = os.path.join(parent_snap_dir, "5C7D85F1")
        os.makedirs(child_sess_dir)
        write_wing_take_wav(os.path.join(child_sess_dir, "00000001.WAV"), 8, 48000, 0, 64)
        write_selog_bin(os.path.join(child_sess_dir, "SE_LOG.BIN"), 0x5C7D85F1, 8, 48000, [64], [], "TEST")
        with open(os.path.join(child_sess_dir, "corrupt.snap"), "wb") as cf:
            cf.write(b"\x00\x28\x00\x00\x00\x1e\x00\x00\x00\xe6\xff\xff" * 64)
        with open(os.path.join(parent_snap_dir, "valid.snap"), "w", encoding="utf-8") as vf:
            json.dump({"ae_data": {"io": {"in": {"LCL": {"1": {"mode": "M", "name": "RECOVERED_KICK"}}}, "out": {"CRD": {"1": {"grp": "LCL", "in": 1}}}}}}, vf)
        out_rec = os.path.join(tmp, "recovered_out")
        res_rec = subprocess.run([EXE, child_sess_dir, "-o", out_rec], capture_output=True, text=True, check=True)
        assert "01_RECOVERED_KICK.wav" in os.listdir(out_rec), f"Did not fall back past corrupt .snap: {os.listdir(out_rec)}"
        assert "Corrupted non-JSON .snap skipped" in res_rec.stdout

        print("[PASS] Security hardening tests (path traversal, reserved device names, JSON depth bomb, corrupt binary headers & corrupt .snap recovery) verified")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    test_version()
    test_splitter()
    test_security_hardening()
    if os.environ.get("CI", "").lower() == "true" or "--test-installer" in sys.argv:
        test_installer()
    print("\nALL TESTS PASSED.")
