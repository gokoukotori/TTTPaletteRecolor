# TTT Palette Recolor

TexTransTool の MultiLayerImageCanvas（MLIC）に配色補正レイヤーを追加し、元のテクスチャを保持したまま色を変更できます。

## 導入

Unity 2022.3 以降、TexTransTool `1.1.0-beta.9`、TexTransCore `0.3.0-beta.2`、NDMF `^1.15.1` が必要です。

## 使い方

1. MLIC またはそのレイヤーフォルダーを選び、`GameObject > GokouKotori > TTT Palette Recolor > 配色補正レイヤーを追加` を実行します。
2. 一部の UV に絞る場合は、Inspector の「UV アイランド」を開き、テクスチャプレビュー上で対象をクリックします。複数選択でき、選択済みの島はもう一度クリックすると解除できます。
3. 「パレット集」から選ぶか、「配色理論」の「ベース色から生成」を使います。選択中は、代表色の抽出と色補正に選択した範囲を使います。「選択をクリア」で使用中の UV 全体に戻ります。

複数のパーツが同じテクスチャ画素を参照する場合、その画素の補正はすべての該当パーツに反映されます。

自動配色では、合成済みの画像から陰影と繰り返しのある2色の柄を分離できた場合、明るい地色に「ベース」、暗い地色に「ペア」を使います。主な生地に囲まれた装飾が柄の暗い地色と一致すると、装飾にも「ペア」を使います。手動で指定した色と「元色を維持」が優先されます。柄の判定に元のレイヤー構成や推論環境は不要です。

## 類似部位の選択（任意）

「UV アイランド」で片袖や紐などを選び、「DINOv3 で類似部位を追加」を押します。4方向の見た目、色の分布、メッシュの継ぎ目から対応する島を追加します。余分な島はクリックで外せます。結果は通常の UV 選択として保存され、再表示やビルドに推論環境は不要です。

ローカル推論には Unity から `python` で起動できる Python 3 と `numpy`、`onnxruntime` が必要です。[DINOv3 ViT-B/16 の ONNX 版](https://huggingface.co/onnx-community/dinov3-vitb16-pretrain-lvd1689m-ONNX/tree/main/onnx) の `model.onnx` と `model.onnx_data` をプロジェクト内の `Library/PaletteRecolor/DinoV3/` に配置してください。モデルは同梱していません。[DINOv3 の利用条件](https://github.com/facebookresearch/dinov3/blob/main/LICENSE.md)が適用されます。
