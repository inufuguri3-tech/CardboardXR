# Phone Apps（スマホ内アプリをVR空間で使う）

CardboardXRに「Phone Apps」デモを追加した改造版です。Roblox、Playストア、ブラウザなどの
スマホ内アプリを、VR空間に浮かぶ大きなスクリーン（約2.2m幅、2m先）に表示して操作できます。

## しくみ

- **Shizuku**（ADB権限をアプリに貸すアプリ）経由で、シェル権限のサービス
  （`Assets/Plugins/Android/PhoneScreenService.java`）を起動します。
- そのサービスが**仮想ディスプレイ**（1280×720）を作り、選んだアプリをその上で起動します。
- 仮想ディスプレイの映像を`ImageReader`で受け取り、毎フレームUnityのテクスチャへコピーして、
  3Dスクリーンに貼ります（`PhoneScreenBridge.java`、`PhoneDemo.cs`）。
- 手をカメラに映すと、手の向き（目から人差し指の付け根を通る線）で狙います。白い点が狙っている
  場所です。ピンチするとタッチになり（点が黄色）、ピンチしたまま手を動かすとドラッグやスクロール
  になります。手が見えないときは、今までどおり視線で狙います（スマホ画面のタップでもタッチ）。

## 使い方

1. Playストアから **Shizuku** をインストールし、ワイヤレスデバッグで起動します
   （Shizukuアプリ内の説明どおりに操作します。スマホを再起動するたびに必要です）。
2. この改造版APKをインストールします（アプリ名はCardboardXRのまま、ID `com.cardboardxr.phoneapps`）。
3. アプリライブラリで **Phone Apps** を開きます。
4. 初回はShizukuの許可ダイアログがスマホ画面に出るので、ビューアから出して「許可」をタップします。
5. 「Connect」を押すと接続し、アプリ一覧が出ます。Roblox / Play Store / Chrome が先頭に並びます。
6. ツールバーの「Back」は戻るキー、「Apps」はアプリ一覧、「Recenter」はスクリーンを正面に置き直します。

## 制約

- 日本語のアプリ名はVRのフォントで描けないため、英語名やパッケージ名から作った名前で表示します。
- 文字入力のキーボードは、仮想ディスプレイ上に出ない機種があります。
- 決済画面など、保護された画面は黒く表示されます。
- Robloxは仮想ディスプレイで重くなったり、正しく表示されなかったりすることがあります。
- 映像の遅延は、端末によって数十ミリ秒あります。

## ビルド（GitHub Actions）

`.github/workflows/android-apk.yml` が、pushするたびにGitHub上でAPKを作ります。
リポジトリの Settings > Secrets and variables > Actions に、次のシークレットが必要です。

- `UNITY_LICENSE`、`UNITY_EMAIL`、`UNITY_PASSWORD`（ https://game.ci/docs/github/activation ）

完成したAPKは、Actionsの実行結果ページの「Artifacts」にある `CardboardXR-PhoneApps-apk` です。
