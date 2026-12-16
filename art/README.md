# 卡图交接与打包

本目录不放参考图库、过程稿、提示词记录或未经公开审核的图片。游戏不读取美术工作区，也不通过联机传图片。只有 DLL 旁 `art/cards/<基础牌 ID>.png` 生效，大小写按 [清单](../docs/CARD_ART.json)。同一基础牌的升级、不同语言、不同战术配方共用一张。每张首次读取后缓存；换图后重启游戏。缺图、超限或解码失败使用占位图，不改变卡牌规则。

## 美术工作区

作者在与源码同级的 `WillOfTheSpire-Art` 中手动使用 Antigravity。已有进度时不要用模板覆盖。若建立新的独立工作区，只需放入 [工作单](../docs/GEMINI_ART.md)、[机器清单](../docs/CARD_ART.json) 和 [进度模板](STATUS.template.md)（改名为 STATUS.md），新建 art/cards、concepts、preview。作者提供的参考材料和批次记录单独保管。工程侧不自动调用 Gemini。

ART-02 采用作者确认的硬边平涂、动作与代价分层、双参考流程。单张单轮交付。现有本地预览为 B01 的 Rage（final）、Wall、Prepare 与 B02 的 Stamp（v5 居中），共 4 张。后续从 Brake、Charge 接续。实际以独立目录的 STATUS.md 和最新确认的批次记录为准。

## 工程侧操作

在源码根目录，用 Windows PowerShell 或 PowerShell 7，配置 README 所述的 STS2_DIR。先核对画面、状态、来源与分发范围；即使目录里有同名 PNG，也不能把返修稿当成定稿。

```powershell
.\tools\Import-CardArt.ps1 -Only Rage,Wall,Prepare,Stamp
.\tools\Import-CardArt.ps1 -Only Rage,Wall,Prepare,Stamp -Apply
dotnet build tests -c Release
dotnet run --project tests -c Release --no-build
.\tests\ImportChecks.ps1
.\tools\Pack-Mod.ps1 -LocalPreview
```

- 默认只检查。默认源目录为同级美术目录中的 art/cards；如有不同可传 `-Source`。写入必须使用 `-Only` 指定 ID。脚本核对 48 张清单、文件名、体积、尺寸、PNG 编码、sRGB、允许的数据块及 CRC32、解码、透明像素和完全相同的文件。视觉构图与来源仍需人工复核。
- `-Apply` 只写入 Git 忽略的 `artifacts/reviewed-cards/`。全部通过再写入；同名同内容跳过，不同内容拒绝覆盖。更新已导入版本时，先把旧文件另行归档再做复核，不能只靠改名绕过校验。
- `-LocalPreview` 在发布内容上叠加本机已选定的卡图，打包到 `artifacts/WillOfTheSpire-<版本>-local-preview.zip`，**只用于本地**。不要上传此包。重复打包时传 `-Suffix b02` 等新后缀，不覆盖旧包。
- 只有作者明确审核可以分发的图片，才可在导入时追加 `-ApprovedForRelease`，写到可提交的 `art/cards/`。再编译，用不带 `-LocalPreview` 的 `Pack-Mod.ps1` 出常规包。脚本校验清单与程序集版本、文件数、解压数据哈希，不复制游戏程序集或源目录里的其他资源。
- 两种包的游戏逻辑、协议与版本相同。v0.9.0 的常规包与源码包不含上述四张待审图。将带图包换回无图包时，必须先移走旧 Mod 文件夹再解压，避免旧 PNG 残留。
