"""Downloads for the packages. A server that is busy for a moment does not end a build: it is asked five times."""
import time, urllib.error, urllib.request
from pathlib import Path


def fetch(url, path, waits=(5, 15, 45, 90)):
    """Puts URL at PATH, or raises. PATH only appears when the download is complete; the caller checks its hash."""
    path = Path(path)
    part = path.with_name(path.name + ".part")
    for wait in (*waits, None):
        try:
            urllib.request.urlretrieve(url, part)
            break
        except (urllib.error.URLError, OSError) as error: # Also a download that ends early.
            code = getattr(error, "code", None)
            if wait is None or code in (401, 403, 404, 410):
                raise
            print(f"  {path.name}: {error}; next try in {wait} s", flush=True)
            time.sleep(wait)
    part.replace(path)
