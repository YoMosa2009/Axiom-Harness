"""The speech models of the packages and of the tests, fetched and checked:  python3 speech_models.py"""
import hashlib
from pathlib import Path
from fetch import fetch

ROOT = Path(__file__).resolve().parents[2]

# The same files, place and checksums as Malx_AI.csproj (IncludeSpeechModel).
MODELS = ROOT / "Malx_AI" / "obj" / "speech-model"
MODEL_URL = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/"
SPEECH_MODELS = {"ggml-base-q5_1.bin": "422F1AE452ADE6F30A004D7E5C6A43195E4433BC370BF23FAC9CC591F01A8898",
                 "ggml-small-q5_1.bin": "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB"}


def speech_models():
    MODELS.mkdir(parents=True, exist_ok=True)
    for name, sha256 in SPEECH_MODELS.items():
        path = MODELS / name
        if not path.is_file():
            print("fetching", name, flush=True)
            fetch(MODEL_URL + name, path)
        with path.open("rb") as file:
            if hashlib.file_digest(file, "sha256").hexdigest().upper() != sha256:
                path.unlink()
                raise SystemExit(f"{name} did not match its SHA-256 and was deleted; run again")


if __name__ == "__main__":
    speech_models()
