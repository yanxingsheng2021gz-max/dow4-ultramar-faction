# Ultramar - Standalone Ultramarines Faction (V2.0.5 HF1)

> Standalone local-skirmish Ultramarines chapter for *Warhammer 40,000: Dawn of War IV* (ModKit slot 7). Vanilla Space Marines remain untouched. Release packages are published on [Nexus Mods #128](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/128).

**小规模冲突专用（V2.0.5 HF1 已在 Nexus Mods #128 发布）。** 在新单人遭遇战的阵营下拉框中选带银白 U 的「极限战士」，再选卡尔加或提古里乌斯。只在涂装工具中选择蓝甲不会激活战团能力。原版「星际战士」与极限战士同时保留。

**Local skirmish only.** Pick Ultramarines in the faction dropdown. This is a separately selectable chapter with the native Space Marine battle rules, not a global replacement. Published as V2.0.5 (HF1) on Nexus Mods #128.

## 2.0.5 HF1 升级提示热修

- 在原生装备栏逐格创建与整批刷新两条路径中，只有本地极限战士已核实的私有晋升槽交给独立晋升按钮。原生装备、其他阵营和第三方槽位保留。
- 渗透者正在换装通讯或医疗设备时，如选项和条件资料暂时未对应，只延后这一条提示。正常提示、换装进度、消耗、取消、晋升条件和战斗数值不变。
- 版本仍显示为 2.0.5，热修 DLL 版本为 2.0.5.1。新日志需看到 `Ultramar 2.0.5 ready | HF1 |`。请在同一次启动中连续开两局，第二局选渗透者，换装通讯阵列并悬停另一项，确认提示和训练都正常。没有执行实机复测前不宣称零异常。

**Upgrade tooltip hotfix.** Verified private promotions use their own controls, including during per-slot grid rebuilds. When an Infiltrator refit temporarily leaves the native condition data incomplete, only the affected tooltip is deferred. Orders, equipment, payment and combat values are unchanged. The log marker is `Ultramar 2.0.5 ready | HF1 |`.

## 2.0.5 大厅与语言修复

- 更改队友或对手的阵营、AI 难度后，重新核实本地槽位和英雄菜单。切出极限战士就释放头像，切回后重新绑定，不改其他玩家、电脑或其他模组的独立图片。
- MCM 的 UI Language 设为 `zh` 固定中文、`en` 固定英文，`auto` 跟随游戏**文字**语言，不是语音语言。游戏语言服务尚未就绪时先采用统一的界面语言；非中文语言使用英文。切换不写入游戏语言设置。原版或其他插件的文本不归本模组管理。
- 修复同一小队未换选时的晋升标签、字体和本方建筑标题刷新。缩短二阶中文提示的间距，不改变费用、条件或效果。未改变战斗参数、晋升路线、涂装和热键。
- 只处理玩家自己明确选择的极限战士。允许使用不同 ID 和阵营位的其他内容包，禁止重复占用 7 号位或相同私有 ID。行星征服战役仍不支持。不要为已有战役存档移除它需要的依赖。

**Lobby and language fixes.** The local commander portraits rebind after AI or faction changes. In MCM select `en`, `zh`, or `auto` to follow the game's text language. Existing promotion labels and building titles refresh without reselecting a squad. This does not set the game's language or change combat balance. Leave slot 7 and the Ultramarines IDs free. Third-party campaign support is not included.

## 本版玩法

- 大厅的 7 号选择只代表极限战士。对战继续使用原生星际战士的建筑、研究、装备、指挥点和复活。确认玩家身份后，本地军队才获得战团加成。不支持联机、回放、读入旧战斗、原版战役或行星征服。
- **卡尔加 F2「马库拉格近卫」**：沿用原生选点、8 指挥点基础消耗和 240 秒基础冷却。每场首次成功增援为一队三人剑盾亲卫，之后增援为基础老兵等级 4 的普通剑卫，可正常付费晋升。首队阵亡也不重置，兵营招募的剑卫不赠送等级。取消选点不能消耗首召。未核实策略身份时不改原版操作；出生身份不明时不会误把普通队升级成亲卫。
- 投送改用原生运兵雷鹰，不使用终结者传送特效。若投送条件在派遣前不满足，保留直接增援；一旦向引擎提交，不补发第二队。未核实到实体出生回执前不授予专属身份。
- 首召亲卫与可付费晋升的「胜利卫队」是不同单位身份。未计教条、老练和临时效果时，普通剑卫 / 胜利卫队 / 马库拉格近卫的生命目标分别为 2640 / 3600 / 4800，近战档为 151.2 / 192 / 260，动力剑穿甲为 5 / 6 / 7。面板为游戏实时数值，不是固定写死的显示。普通部队不能晋升成马库拉格近卫，首召亲卫也不能再购买胜利卫队。
- 17 条付费晋升中有 4 条二阶路线。仲裁者需要二级兵营；第一阶消耗 160 征用和 10 电力，训练 15 秒。未计其他加成的满编生命为 1600 → 1800。老练 5 级且完成前阶、拥有二级英杰圣所后可再升为第一连肃卫老兵。
- 终结者换突击炮或重喷火时，只有在确认编制变化后才校正基础生命。晋升基础目标 4500；伤势和老练保留。不提高游戏的共享军士或重武器手模型数值。
- 原生策略栏旁的「教条」「指挥」仅用鼠标。毁灭者、战术、突击三种教条平时互斥；卡尔加的灵活应变可暂时并用两种。提古里乌斯另有「预知打击」和「先知之眼」。指挥官未出场或倒地时不开放对应战术。未重绑 F4 或 F5，快速存档仍由游戏处理。
- 仅确认过的本地生产者使用战团招募价格和训练时间。基础人口、维护、收入、原版研究和预备队定价保持原生。没有修改其他玩家的单位模板。
- 恢复本方建筑名称，保留原版价格和说明。战团色包含 14 套方案。首召近卫为深蓝甲、金盔、金肩、绯红布料和金色盾边，胜利卫队保留白盔，侦察兵保留低可视蓝。涂装只改变模型原有的材质分区，不增加披风或替换模型。
- 战团长的首召、数值和晋升属于本作的玩法设计。仍用原版剑卫、终结者连长和首席智库模型，没有替换骨骼、动画或新增可选英雄。

## Installation / 安装

Steam build 27447005, Patch 2 (7153.120364). Requires initialized BepInEx 6 IL2CPP and [DoW4 ModKit 0.5.0](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/12). MCM is optional. Astartes Overhaul / SM2 Chapter Decals supplies the extra colour schemes. No third-party plugins or personal artwork are bundled.

1. Close the game. Back up the previous Ultramar plugin and pack outside BepInEx. Preserve any optional local PNGs. Do not leave the older vanilla overhaul, the old Ultramar.Conquest companion, or a duplicate slot 7 pack enabled.
2. Merge the Nexus archive's BepInEx tree into the **inner** directory containing DawnOfWar4.exe. Keep the DLL and roster from the same release. Leave other mods and saves alone. Select zh, en or auto in MCM. For the special F2 leave Combat, Veteran Promotions and Commanders enabled.
3. Optional, user-supplied PNGs in `BepInEx/plugins/DoW4.ModKit.Packs/Ultramarines/`: `calgar.png` and `tigurius.png` are lobby portraits, `macragge-f2.png` is the first Calgar F2 picture, and `macragge-card.png` is the special squad card. Use PNGs 32 to 2048 pixels per side, at most 6 MiB each. Square framing except the tall squad card (124:206). Missing files keep stock art; the two guard slots fall back to the original Bladeguard images. No game atlas is modified.
4. Start a fresh local skirmish. To revert, close the game and restore the previous verified files. This version does not depend on or change Planetary Conquest. Do not test it on a campaign save.

## 验证边界

首局关注 BepInEx/LogOutput.log：先确认 2.0.5 HF1，再查 [GearHF1]、 [Chapter]、[ChapterPortraits]、[ChapterBuildings]、[GuardArtwork]、[Macragge]、[Terminator]、[Promotions] 与 [Grant]。17/17 表示已登记，不代表已经成功付款。请用购买回执、训练完成、战斗和同步生命读回以及肉眼检查一起判定。

`[ChapterPortraits]` 可查本方头像重新绑定，`[UM Language]` 可查当前语言模式。图片绑定记录不能替代目视检查。`[Macragge] Thunderhawk` 是投送请求，后续增援以 `arrival ... ordinary=True` 的等级为准；原生初始老练科技可与 4 级基础值叠加。旧行星征服存档如依赖原有独立战役桥接插件，请勿用本版覆盖存档。

The chapter keeps normal targeting, payment and cooldown. Only the first confirmed Calgar reinforcement in a new match becomes the Guard of Macragge. The chapter uses the native troop Thunderhawk rather than a Terminator teleport. Later calls summon regular Bladeguard Veterans with a base veterancy of 4, including after the guard dies. Barracks recruits are unaffected. The custom Guard cannot also buy the Victrix upgrade. The two adjacent Codex controls are mouse-only. No multiplayer or campaign support.

Credits: the DoW4 ModKit, MCM, Astartes Overhaul and community contributors. The Blood Angels mod was studied as a design reference only. No other mod's source code, portrait files or exported game textures are included. Unofficial fan project.

## Building from Source / 从源码构建

Requires PowerShell 7.4+ (`pwsh`) on Windows and a local *Dawn of War IV* installation with BepInEx 6 IL2CPP initialized (`dotnet/`, `BepInEx/core/`, `BepInEx/interop/`).

```powershell
$env:DOW4_GAME_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\DawnOfWar4\DawnOfWar4'
pwsh ./build.ps1
pwsh ./VerifyBinary.ps1
```

## License

MIT License — Copyright (c) 2026 Xingsheng Yan. See [LICENSE](LICENSE).
