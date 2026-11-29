"""Append one record per epoch to a WATCH-compatible metrics file."""

import argparse
import json
from pathlib import Path


def report_epoch(path: Path, epoch: int, total_epochs: int, loss: float, accuracy: float) -> None:
    record = {"epoch": epoch, "total_epochs": total_epochs, "loss": loss, "accuracy": accuracy}
    with path.open("a", encoding="utf-8") as stream:
        stream.write(json.dumps(record, allow_nan=False) + "\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("path", type=Path)
    parser.add_argument("epoch", type=int)
    parser.add_argument("total_epochs", type=int)
    parser.add_argument("loss", type=float)
    parser.add_argument("accuracy", type=float)
    args = parser.parse_args()
    report_epoch(args.path, args.epoch, args.total_epochs, args.loss, args.accuracy)

