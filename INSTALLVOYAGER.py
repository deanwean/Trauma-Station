#!/usr/bin/env python3

import os
import sys
from datetime import datetime
from pathlib import Path
from tempfile import mkstemp


def main():
    root = Path(__file__).resolve().parent
    source = root / "Resources" / "Maps" / "voyager.yml"
    override = root / "bin" / "Content.Server" / "data" / "Maps" / "voyager.yml"

    try:
        if not source.is_file():
            raise FileNotFoundError(f"Resources map does not exist: {source}")

        if override.parent.resolve() == source.parent.resolve():
            print("The server Maps directory already points to Resources/Maps.")
        elif override.is_file() or override.is_symlink():
            timestamp = datetime.now().strftime("%Y%m%d-%H%M%S")
            descriptor, backup_path = mkstemp(
                prefix=f"voyager.{timestamp}-", suffix=".yml.bak", dir=override.parent
            )
            backup = Path(backup_path)
            try:
                os.close(descriptor)
                override.replace(backup)
            except OSError:
                backup.unlink(missing_ok=True)
                raise
            print(f"Archived local Voyager override at {backup}")
        elif override.exists():
            raise OSError(f"Voyager override is not a map file: {override}")
        else:
            print("No local Voyager override found.")
    except OSError as error:
        print(f"Voyager override cleanup failed: {error}", file=sys.stderr)
        return 1

    print(f"Voyager will load from {source}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
