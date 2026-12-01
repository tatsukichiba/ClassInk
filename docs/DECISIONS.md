# 設計判断

## 2026-12-01 — 安全な終了とPC操作への切替

- 「保存しない」の応答と復旧削除が同期完了すると、Closingハンドラー内のCloseが再入して例外になる。終了の確定後にDispatcherへCloseを予約し、閉じる処理の間はキャプチャ・子ウィンドウの再表示を抑止する。[WPF Window.Closing](https://learn.microsoft.com/en-us/dotnet/api/system.windows.window.closing)を参照。
- 書き込み時は既存の静止画編集を維持し、PC操作時だけ元の画面を隠して注釈の透明画像を表示する。レイヤーウィンドウへWS_EX_TRANSPARENTとWS_EX_NOACTIVATEを付与して入力を下のアプリへ渡す。[Windowsのレイヤーウィンドウ](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features)を参照。OS設定変更や管理者権限は不要。
- 復帰時は操作パネルと注釈層を隠してから背景を再取得する。注釈のオブジェクト情報は元のエディターへ残すため、復帰後も編集可能。下のアプリのスクロールを注釈へ追従させる機能は含めない。
- 右クリックメニューはNoteEditorの共通機能とし、各画面が既存のコピー・貼り付け・履歴処理を接続する。終了・PC操作など画面固有の項目だけ追加する。依存関係や保存形式は変更しない。

## 2026-12-01 — 範囲コピー・画像編集とGitHub管理

- 利用者の指示により `tatsukichiba/ClassInk` に非公開リポジトリを作成。ソースをコミット・pushし、GitHub ActionsでWindowsビルドと通常テストを実行する。ノートとキャプチャ生成物は含めない。
- UI上の呼び名を「画面拡大」に統一。起動直後は全体表示・範囲選択・矢印カーソルとし、利用者がホイールで拡大する。ノートの全画面表示は別機能として表示する。
- 範囲選択は描画オブジェクトの選択とは分ける。Shiftで正方形へ制約する。範囲の見た目は画像化してコピーし、注釈オブジェクトのコピーと全画面の取り込みは編集可能な情報を保持する。
- 既存のIsBackgroundを含む画像はノート上で選択できるようにする。画面拡大の元のキャプチャだけは固定する。保存スキーマは変更しない。
- トリミングは新しい画像資産へ置き換える。オブジェクトIDと他の注釈は維持し、旧画像への参照をUndoに残す。
- 案内とメニューは初期表示後に自動非表示。メニュー上・選択中・文字入力中は待つ。Tabは表示切替、Escは終了と文言を分け、マウス用の再表示ボタンも残す。
- クリップボードのOLE転送で実際にエラーを観測したため、PNG・標準DIB・独自JSONをWin32の共有メモリへ即時転送する。所有権をOSへ渡し、短い排他区間と回数上限付きの再試行を使う。プロセス終了後の読み取りも検証した。[SetClipboardDataの仕様](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setclipboarddata)、[WPF側で報告された転送問題](https://github.com/dotnet/wpf/issues/9901)を参照。OS設定やセキュリティ設定は変更しない。

## 2026-12-01

### .NET 10 / WPF / InkCanvas

指定のWindowsデスクトップ構成を維持し、標準のInkCanvasとTextBoxを使う。外部NuGetパッケージは追加しない。[.NET 10の公式概要](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/overview)、[InkCanvas公式資料](https://learn.microsoft.com/en-us/dotnet/api/system.windows.controls.inkcanvas?view=windowsdesktop-10.0)を参照。サードパーティライブラリの追加に伴うライセンス判断は現段階では発生していない。

### 静止画方式の画面注釈

初期仕様に従い、GDIキャプチャの静止画を編集する。ノート投影とは別の導線を用意し、画面注釈では余白と固定ツール領域を除去する。[ZoomItの公式説明](https://learn.microsoft.com/en-us/sysinternals/downloads/zoomit)を参考にホットキー・拡大・文字入力・素早い終了を重視するが、独自の画像やUI素材は使用しない。ライブズーム・OSの画面複製設定は実装しない。

### 文字入力と編集

別ダイアログを廃止し、TextObjectと同じ論理位置にWPF TextBoxを表示する。既存のTextObjectのID・色・文字サイズ・位置・サイズを保持するため、保存形式の変更は不要。入力確定単位でノート履歴へ記録し、文字入力中のUndoはTextBoxに任せる。文字本体のドラッグ移動はInkCanvasの枠線を狙わなくても行えるようにする。

### 保存とPDF

`.classink` はバージョン1のZIP形式。既存ファイルを保存途中のデータで置き換えない。自動保存は復旧用の別ファイルへ行う。

PDFは初版ではWPFで144dpiへ描画しJPEGをPDFへ埋め込む。日本語フォントの埋め込みを必要としないが、文字検索・線のベクター保持はできない。制約を画面とREADMEへ明示する。

### 検証用画面

操作確認用のウィンドウはユーザー設定・ノート・ホットキーを使わない。実際のMainWindowを起動するアプリケーションの起動処理を呼ばず、同じリソースと編集コントロールを使う独立したテストセッションとする。
