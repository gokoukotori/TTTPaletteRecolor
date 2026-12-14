"""Pool DINOv3 patches on the UV islands visible in each orthographic view."""
import sys

import numpy as np
import onnxruntime as ort


def normalize(x):
    return x / np.maximum(np.linalg.norm(x, axis=-1, keepdims=True), 1e-8)


def extract(model, stream):
    # Unity writes little-endian RGBA32, UV island indices, then view-to-texel maps.
    size, length, islands, views = map(int, np.frombuffer(stream.read(16), "<i4"))
    rgba = np.frombuffer(stream.read(4 * length), np.uint8).reshape(length, 4)
    labels = np.frombuffer(stream.read(4 * length), "<i4")
    session = ort.InferenceSession(model, providers=["CPUExecutionProvider"])
    mean = np.array([0.485, 0.456, 0.406], np.float32)
    std = np.array([0.229, 0.224, 0.225], np.float32)
    grid = size // 16
    totals = np.zeros(islands, np.int64)
    pooled = None
    for _ in range(views):
        uv = np.frombuffer(stream.read(size * size * 4), "<i4").reshape(size, size)
        visible = (uv >= 0) & (labels[uv] >= 0) & (rgba[uv, 3] >= 13)
        if not visible.any():
            continue
        image = np.where(visible[:, :, None], rgba[uv, :3], 128)
        x = (image.astype(np.float32) / 255 - mean) / std
        hidden = session.run(["last_hidden_state"], {"pixel_values": x.transpose(2, 0, 1)[None]})[0]
        # Discard the CLS token and four registers.
        patches = normalize(hidden[0, 5:])
        if (patches.shape[0] != grid * grid or patches.shape[1] not in (384, 768)
                or not np.isfinite(patches).all()):
            raise ValueError("Expected DINOv3 ViT-S/16 or ViT-B/16 patch features")
        if pooled is None:
            pooled = np.zeros((islands, patches.shape[1]), np.float32)
        # Count actual visible pixels. A mixed patch is never assigned wholesale
        # to the island under its centre.
        y, x = np.nonzero(visible)
        patch = (y // 16) * grid + x // 16
        keys, weights = np.unique(labels[uv[visible]] * (grid * grid) + patch, return_counts=True)
        region, token = np.divmod(keys, grid * grid)
        np.add.at(pooled, region, patches[token] * weights[:, None])
        np.add.at(totals, region, weights)

    if pooled is None:
        raise ValueError("No visible UV islands")
    pooled[totals < 32] = 0
    return normalize(pooled)


if __name__ == "__main__":
    features = extract(sys.argv[1], sys.stdin.buffer)
    sys.stdout.buffer.write(features.astype("<f4", copy=False).tobytes())
