# Project Elysia 記憶系統規劃書

這份文件記錄 Project Elysia 記憶系統的設計原則、已完成內容（Stage 1）以及後續演進路線（Stage 2～3），作為開發與接續迭代的基準文件。

---

## 1. 設計目標與核心原則

1. **真實感與陪伴感（而非客服感）：** 記憶不只是冷冰冰的用戶資料表，還包含角色自己的主觀回憶、時間流逝感與互動餘韻。
2. **防止角色同質化：** 角色卡（例如 `Backend/core/cyrene_character_card.json`）永遠是不可覆蓋的人格底座；長期回憶以**角色第一人稱口吻與性格視角**撰寫，確保不同角色對同一件事有不同感受。
3. **不拖慢即時語音延遲：** 記憶讀取為本機快速 I/O；耗時的記憶提煉一律在回覆與語音送出後於**背景非同步執行**。
4. **天然解耦、面向多用戶與多角色：** 所有記憶資料以 `(user_id, character_id)` 兩層隔離，且儲存層透過 `MemoryStore` 介面抽離，方便日後無痛切換至資料庫並對接 [deployment-blueprint.md](./deployment-blueprint.md) 的多端／網頁架構。
5. **漸進式演進（MVP 優先）：** 先以人類可讀的 JSON 檔建立最小閉環、方便邊測邊調，再逐步擴展到 SQLite、檢索與前端 UI。

---

## 2. 系統架構與模組分工

| 模組 | 檔案 | 職責 |
| :--- | :--- | :--- |
| 設定層 | `Backend/core/config.py` | 記憶開關、路徑、視窗大小、整理頻率、條數上限與除錯開關 |
| 儲存層 | `Backend/core/memory_store.py` | `MemoryStore` 抽象介面 + `JsonMemoryStore`（路徑安全過濾、原子寫入、每組 key 獨立執行緒鎖） |
| 邏輯層 | `Backend/core/memory_manager.py` | 時間與熟悉度階段計算、去殼 Prompt 排版、滑動視窗管理、背景記憶提煉與合併 |
| 模型層 | `Backend/core/llm_handler.py` | 組裝 `system`（角色卡 + 規則 + 記憶）與多輪 `user`/`assistant` 對話、驗證回覆有效性 |
| 入口層 | `Backend/core/elysia_server.py`、`Backend/core/run.py` | 在語音／文字回覆送出後同步寫入短期原話，並在背景觸發記憶整理 |
| 測試 | `Backend/tests/test_memory_system.py` | 以 mock 驗證隔離性、視窗裁切、並發寫入保護與 Prompt 組裝 |

資料夾 `Backend/data/` 已加入 `.gitignore`，避免本機聊天與記憶檔被誤提交到 Git。

---

## 3. 分階段路線圖

### Stage 1：MVP 最小可用閉環（已完成）

- [x] **可替換的 JSON 儲存層：** 按 `Backend/data/memories/<user_id>/<character_id>.json` 隔離存檔，支援原子寫入與並發鎖。
- [x] **短期滑動視窗（預設 10 輪）：** `recent_turns` 統一以 `content` 存說話內容，並附帶 `distilled` 標記；超出視窗時僅裁切已整理過的舊原話。
- [x] **時間與熟悉度感知：** 注入目前現實時間、距離上次對話間隔與四階段熟悉度（`stranger` → `acquaintance` → `close` → `intimate_companion`），避免初識階段裝熟。
- [x] **背景非同步記憶提煉（`MemoryDistill`）：**
  - `user_facts`：客觀用戶事實（上限預設 15 條）。
  - `character_memories`：角色第一人稱視角的重要回憶，附 `importance` 1～5（上限預設 20 條）。
  - `state.last_mood_note`：上次互動後的情緒餘韻（單句覆蓋，日常寒暄只更新此項）。
- [x] **後端雙輸入準備：** `elysia_server.py` 同時支援 `audio_data` 與 `text_data` 事件（可帶 `user_id`、`character_id`、`tts_enabled`）。
- [x] **除錯透明化：** 終端 `[MEMORY]` 日誌 + `.env` 可開啟 `LLM_DEBUG_PROMPT=true` 檢視完整送出的 Prompt。

#### Stage 1 已知限制（留待 Stage 2 處理）
- `user_facts` 超過上限時以 FIFO 刪除最舊條目，早期核心資料（如名字、稱呼）長期可能被擠出。
- 事實目前僅支援「新增」，尚未支援「更新或覆蓋舊事實」（例如用戶偏好改變時）。
- 長期記憶目前全量注入 Prompt，條數增加後需加入相關性篩選。
- 尚無長段舊對話的階段性摘要（只保留抽取出的事實與回憶）。

---

### Stage 2：記憶品質強化、SQLite 與管理介面（規劃中）

- [ ] **核心用戶檔案保護：** 將名字、稱呼、重要偏好等核心欄位獨立或分級，避免被 FIFO 淘汰。
- [ ] **覆蓋式事實更新與去重（`UPDATE` / `DELETE`）：** 允許記憶整理器輸出「新增／更新／刪除」動作，像狀態表一樣就地覆蓋近況與偏好變更，避免新舊矛盾並控制 Token 封頂。
- [ ] **儲存層升級為 SQLite：** 新增 `SqliteMemoryStore` 實作 `MemoryStore` 介面（單檔資料庫、多用戶並發安全），上層 `MemoryManager` 無須改寫。
- [ ] **本機毫秒級按需檢索（0TK 常駐思路）：** 當長期回憶累積超過數十條後，不再全量注入，改以本機低延遲混合檢索（BM25 / 中文 N-gram 關鍵字 + 輕量語意召回）在預算上限內只注入最相關的 Top-K 條目。
- [ ] **記憶管理介面：** 在後端暴露查詢、編輯、刪除、重置記憶的 WebSocket／HTTP 介面，準備對接 Unity 或網頁版「記憶管理視窗」。
- [ ] **獨立提煉模型設定（可選）：** 允許後台 `MemoryDistill` 指定與主對話不同的快速／低成本模型，降低長期運行開銷。

---

### Stage 3：多端上線與長期演化（配合部署藍圖）

- [ ] **串接真實多用戶身分：** 對接 [deployment-blueprint.md](./deployment-blueprint.md) 網關驗證後的 `user_id` 與多角色切換。
- [ ] **長週期記憶自動合併（Auto-Merge / Consolidation）：** 累積超過門檻時，定期在背景將最早一批零散回憶濃縮成精煉的階段性長期印象，避免早期重要記憶被直接淘汰。
- [ ] **進階關係與情緒狀態：** 在不破壞角色卡邊界的前提下，建立更細膩的關係狀態與約定追蹤。

---

## 4. 外部參考與架構啟發

以下整理自實測與研究 SillyTavern 生態記憶插件 **[AlbusKen/shujuku（龍血玄黃·數據庫）](https://github.com/AlbusKen/shujuku)** 所獲得的設計啟發，作為 Stage 2～3 的決策備忘：

### 值得借鑑的設計
1. **「0TK 常駐 ＋ 按需召回」的 Token 封頂思路：** 透過「固定短視窗 ＋ 覆蓋式狀態欄位 ＋ 預算封頂的 Top-K 相關回憶」，讓主對話 Prompt 的 Token 達到穩定水位後不再隨輪數無止境膨脹。
2. **本機混合演算法檢索（Hybrid Recall）：** 以本機 BM25／中文 N-gram 與實體匹配搭配輕量向量召回，無須在說話前多跑一次 LLM 即可毫秒級挑出相關記憶，極度契合即時語音場景。
3. **階段性自動合併（Auto-Merge）：** 舊回憶不直接丟棄，而是達門檻後壓縮成高密度遠期摘要，兼顧長期連續性與長度控制。
4. **對話與提煉模型分離：** 主對話專注人設表現，後台記憶整理與合併可獨立配置輕量模型或調整頻率。

### 明確不照搬的雷區（與本專案定位不合）
1. **不做主回覆前的前置控制 Agent：** 語音陪伴對首音延遲極敏感，絕不在主 LLM 回覆前再串一次 LLM 做條目篩選。
2. **不做重型 TRPG 多表格系統（背包／技能／任務數值表）：** 本專案核心是日常陪伴與角色活人感，過度表格化會沖淡「角色第一人稱主觀回憶」並增加填表出錯率。

---

## 5. 驗證方式

執行單元測試（使用本機 mock，不需連外部 LLM API）：

```powershell
Backend\.venv\Scripts\python.exe -m unittest Backend\tests\test_memory_system.py -v
```

語法檢查：

```powershell
Backend\.venv\Scripts\python.exe -m py_compile Backend\core\config.py Backend\core\memory_store.py Backend\core\memory_manager.py Backend\core\llm_handler.py Backend\core\elysia_server.py Backend\core\run.py
```
