# CD Info Works の翻訳 / Translating CD Info Works

アプリと同じフォルダーにある `Language` に、言語別のUTF-8 JSONファイルを置きます。ファイル名には言語コードを使います。たとえばフランス語は `fr.json`、カナダのフランス語は `fr-CA.json` です。

1. `en.json` をコピーし、新しい言語のファイル名にします。
2. `name` に設定画面に表示する言語名を書き、`strings` の値を翻訳します。キーの名前と `{0}`、`{1:00}` などの差し込み記号は保持してください。
3. UTF-8で保存し、CD Info Worksを再起動します。「設定」→「一般」→「言語」で選び、「保存」を押します。

Place translation files in the `Language` folder beside CD Info Works. Copy `en.json`, name it for the language code, such as `fr.json` or `fr-CA.json`, and set `name` to the language name shown in Settings. Translate each value in `strings` and keep the keys and placeholders such as `{0}` and `{1:00}`. Save as UTF-8, restart, then select the language under Settings → General → Language and save.

A file may contain a partial translation. Missing text falls back to the base language, then English. Keep the original files as a reference. A file with invalid JSON is skipped, and invalid format placeholders fall back to the embedded text.

```json
{
  "name": "Français",
  "strings": {
    "SettingsLabel": "Paramètres",
    "TagSelection": "{0} fichier(s) sélectionné(s) sur {1}"
  }
}
```

翻訳を共有する場合は作成したJSONファイルを渡してください。ソースへの追加先は `src/CDInfoWorks.Desktop/Language` です。

Share the JSON file to distribute your translation. In the source tree, language files go in `src/CDInfoWorks.Desktop/Language`.
