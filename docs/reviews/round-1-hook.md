# Round 1 评审：Hook / Renderer（Windows / C++/WinRT）

评审对象：`docs/PLAN.md` v0.1 DRAFT-1，§5、§9.2、§11 及相关接口（§4.3、§4.6、§4.7、§6）。

基线证据：`baseline-snapshot/24H2/src/WinControlBar.Hook/hook_tap.cpp`、`config.h/.cpp`、`build_hook.bat`、`WinControlBar.Hook.def`，以及 `WinControlBar.App/Services/HookInjectorService.cs`。下文行号均指该原始基线快照。

评审范围：只读评审；未改源码或 PLAN，只新增本文件。宿主机无 MSVC/Windows SDK，**本评审没有编译或运行验证任何 WinRT/管道代码**；C++/WinRT 重载、委托类型与布局行为必须以克隆机内真实编译和 E2E 为准。

分级：**blocker** = 按计划原样实现可能 UAF/死锁/挂起，或使验收不可信，冻结前必须改设计；**major** = 实现前必须明确的正确性、兼容性或验证缺口；**minor** = 容易修的编译/维护/体验问题。

## 0. 结论摘要

总体方向可行：注入进程内渲染器只消费受限模型，Hub 用命名管道推送快照、Hook 回送本地事件，职责划分合理。但 §5.3/§5.7 的线程与所有权模型、§5.1 的同步管道实现按原文落地不够安全；滑块事件状态机仍停留在草稿，不能直接编码。

| 编号 | 级别 | 结论 |
|---|---|---|
| H-01 | blocker | 桥线程和 `RunAsync` 回调捕获裸 `this`；`unique_ptr` 成员/COM 对象销毁后仍可回调，UAF |
| H-02 | blocker | `m_dispatcher` 跨线程无同步，且启动依赖它；计划自己列出的两个选项都还没有形成可编码契约 |
| H-03 | major | `m_stop` 不复位、旧 epoch 的桥不停止；重注入时旧客户端可占住唯一管道 |
| H-04 | major | 原始基线 watcher 写 `m_config` 与 UI 读是数据竞争；新定时/回调路径不得继续读裸 `m_config` |
| P-01 | blocker | `Stop`/写失败跨线程关句柄、同步 `ReadFile`/`WriteFile`、句柄复用竞态均未定义；有挂起/UAF 风险 |
| P-02 | major | UI 线程直接 `WriteFile` 可冻结控制中心；应改为有界出站队列 + I/O 线程 |
| P-03 | major | 64 KiB 与 256 KiB 上限互相矛盾；64 KiB 是缓冲区不是帧上限；总控件数无界 |
| P-04 | major | 固定、无认证的管道名可被同用户进程抢先/冒充；必须写清信任边界或加认证 |
| P-05 | major | 事件是至多一次发送，失败丢 commit；需 ack/重试去重或明确不作可靠投递 |
| X-01 | major | 行偏移算式在“仅本模块顺序插入且无异常”下成立，但恢复契约不严密；建议单 DeckHost 行 |
| X-02 | major | 树重建后 `m_deckUi` 非空不代表行仍挂载；且现有亮度移除在行脱离时会跳过恢复 |
| X-03 | minor | 多行同名、字符串拼接布局签名有歧义 |
| U-01 | major | 节流只有 leading-edge 草稿，无 trailing timer；待发值会被丢弃/被远端覆盖，键盘提交依赖失焦 |
| U-02 | major | 仅 PointerPressed 说明 `handledEventsToo=true`；释放/捕获丢失/取消/最终 ValueChanged 顺序未处理 |
| U-03 | major | 乐观值无 ack/超时回滚；Provider 提交后实际值等于旧值时 Hub 可能不广播，滑块永久停在本地值 |
| U-04 | major | 不相交范围先设 Minimum 可能抛错/被强制；远端写 Value 的抑制需 RAII，不能更新发送账本 |
| U-05 | major | L1Grid 增高是否被裁切/能否滚动仅能真机确认；计划只有一个控件且关闭亮度，未覆盖 |
| U-06 | minor | 复制已解析 Foreground 对运行时主题切换可能过期；header Auto 列可挤没 label；离线文案硬编码 |
| J-01 | major | 需要严格 RFC 8259 子集；现有 `config.cpp` 的宽松解析/伪代理项实现不可复用 |
| J-02 | major | 数字必须 locale 无关、有限、整数不溢出；事件输出须最短往返且合法 JSON |
| J-03 | major | “逐项丢弃或整帧拒绝”未定；缺 proto/seq/connected、重复 key/widget、总量、降级策略 |
| B-01 | major | `build_hook.bat:14` 硬编码 VS 路径，与计划装到 `C:\BuildTools` 不一致 |
| B-02 | minor | 缺显式头文件、动态字符串需显式 `hstring`、委托/AddHandler/GridLength API 的编译坑 |
| B-03 | major | 测试矩阵没有 Hook 侧解析器/管道客户端的真实编译测试；E2E 矩阵不足以覆盖状态机 |

**Blockers：H-01、H-02、P-01。**

---

## 1. 原始基线模型核查

### 1.1 COM 与生命周期

- `WinControlBarHook` 同时实现 `IObjectWithSite` 与 `IVisualTreeServiceCallback2`，手写非原子引用计数语义（`hook_tap.cpp:459-460, 547-565`）。`CreateInstance` 的 `QI + Release` 留下一个初始引用（`2497-2503`）；`DllCanUnloadNow` 只看 `g_refCount`（`2523-2525`）。
- 注入入口是 `InitializeXamlDiagnosticsEx(..., HookDllPath, CLSID, DataDir)`（`HookInjectorService.cs:185-191`），返回 `hr==0` 只表示诊断注入调用成功，不表示任何 UI 已建好。`SetSite(non-null)` 完成 `AdviseVisualTreeChange` 后只是启动 watcher（`hook_tap.cpp:567-645`）；控制中心是后续按需创建/销毁的可视树。
- 原始基线大量后台工作捕获裸 `this`：`ScheduleApply` 的 detached `std::thread`（`2416-2428`）、`ScheduleL2HeaderRefresh`（`2017-2038`）、watcher（`2442-2473`）等。只有 `m_watchThread` 在析构里 `join`（`541-543`）；其余 detached 线程和已排队的 `RunAsync` lambda 不持有 COM 引用。`m_stop` 只是原子标志，不能保证对象仍存活。**这是既有隐患，新 Renderer 不能照抄这种模式并再增加一个永久读线程。**
- `SetSite(nullptr)`（`567-592`）只置 `m_stop=true`、退订并释放 COM 成员；不 `join` watcher、不等待异步回调。`m_stop` 在 `SetSite(non-null)` 没有复位。原始基线依赖“旧对象此后不再被调用”，但计划新增的桥客户端不在这个保证内。

### 1.2 Dispatcher

- `m_dispatcher` 是普通 `wuc::CoreDispatcher` 成员（`464`）。仅在 `OnVisualTreeChange` 的 `Add` 分支、`m_dataMutex` 锁内，从首个 `element.Handle` 对应的 `DependencyObject.Dispatcher()` 懒赋值（`690-697`）。它只是 WinRT 包装对象，不是原子类型。
- watcher 在 `m_stop` 循环里无锁读 `m_dispatcher` 再 `RunAsync`（`2462-2467`）；`ScheduleApply` 的 detached 线程也无锁读（`2416-2428`）。**既有代码已有 C++ 数据竞争**；新桥线程若按 §5.3 再读一次，窗口更大。
- `SetSite(non-null)` 返回时通常 `m_dispatcher==nullptr`，所以 §5.7“在 SetSite 里 EnsureDeckStarted，只在 dispatcher 已有值时启动”实际上几乎总是推迟到首次可视树回调；若首次 Add 未被诊断回调捕获、dispatcher 取句柄失败，或控制中心尚未打开，桥不会启动。另一方面 `RunAsync` 可能因 dispatcher 正在关闭而抛/取消；计划只“吞异常”，若此时 `dirty` 已清或仅靠该次调用重试，会丢失唤醒。需先设 dirty/生成号再调度，失败保留待调度标志，由后续可视树事件或 UI timer 重试。

### 1.3 原始基线亮度行（Deck 的 LIFO 基线）

- `BuildBrightnessSliderUI` 取 `sgRow=Grid::GetRow(SlidersGroup)`，先插入一条 Auto `RowDefinition`，再把 `r>=sgRow` 的 `FrameworkElement` 行号 +1，把 `r<sgRow && r+rs>sgRow` 的 RowSpan +1，并把原值放进 weak_ref 两表（`1726-1846`）。
- `RemoveBrightnessUIOnUI` **只有 `if (m_brightnessRow && m_brightnessHost)` 成立才恢复行号/跨度并移除定义**（`821-842`），随后无条件清空记录（`844-849`）。如果亮度行已脱离树而记录仍在（重建/异常），它既不恢复原生行也不恢复定义，却丢掉恢复凭据。Deck 若依赖“先 RemoveDeck 再 RemoveBrightness 即回到基线”，必须先修这个前提。
- `BuildBrightnessSliderUI` 当 `sgRow > RowDefinitions().Size()` 时用 `Append`，但仍记录 `m_brightnessInsertedRow=sgRow`（`1818-1824`），移除时按该索引检查会越界跳过。Deck 不应复制此写法。
- watcher 在后台执行 `m_config = LoadHookConfig(...)`（`2452`），同时 UI 线程在 `ApplyConfigOnUI`、`RestoreAllOnUI`、`ResetScrollToTopOnUI` 等直接读 `m_config`（例如 `2058, 2074, 2350`）。`HookConfig` 含 `std::wstring/vector`，这不是良性的 bool 竞争。新 `ConsumeDeckOnUI` 若同时读 `m_config.enabled`，新增调用时机扩大了该竞争。

### 1.4 配置解析器

`config.cpp` 的 `JsonReader` 只适用于宽松读取自家配置，**不适合协议解析**：`Utf8ToWide` 用 flags=0 接受非法 UTF-8 并替换（`9-16`）；`ReadBool/ReadInt` 只匹配前缀且整数溢出未检查（`138-158`）；`\uXXXX` 不验证十六进制、不合并代理对，直接把每个代理码元编码成三字节 UTF-8（`105-127`）；`SkipValue` 的退化处理不保证递归合法性（`160-191`）。计划另写严格解析器是对的，不应为省代码而复用此实现。

### 1.5 构建

`build_hook.bat:14` 把 `VsDevCmd.bat` 固定在 `C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\...`。计划 §9.1 安装到 `C:\BuildTools`，§9.2 又直接调用该 bat，默认路径不一致会直接构建失败。另 `build_hook.bat:23-26` 当前只有 `config.cpp hook_tap.cpp`，追加两个源文件本身可行；`.def` 仅导出两个 COM 入口，新增普通 C++ 类无需改导出。

---

## 2. COM / 线程 / 生命周期问题

### H-01 [blocker] 桥回调与异步 UI lambda 捕获裸 `this`，析构/重建时 UAF

**证据**：§5.3 `DeckUiState`、`m_deckClient`、`m_deckLatest` 都是 `WinControlBarHook` 成员；回调捕获 `this`、写成员并 `RunAsync(ConsumeDeckOnUI)`。§5.7 析构才 `Stop()+reset()`。即使 `DeckBridgeClient::Stop()` 正确 join 了读线程，已排队的 `RunAsync` lambda、已绑定的 XAML 事件、timer tick 仍可能在对象 `delete` 后执行。原始基线 COM 引用只统计外部 COM 调用，桥线程和 lambda 不持有引用；`m_stop=true` 不是“对象不会死”的同步原语。

**必须修的契约**：

1. 桥线程永远不知道 `WinControlBarHook*`，也不持有/读取任何 XAML 成员。
2. 引入纯数据的 `DeckMailbox`，由 `std::shared_ptr` 管理：互斥量、`std::optional<DeckSnapshot> latest`、`uint64_t generation`、`bool dirty`、可选连接代。桥只调用 `Publish(snapshot)`/`PublishDisconnected()`；回调不会阻塞、不碰 WinRT。
3. 最好由 UI 线程的 `wux::DispatcherTimer`（约 33 ms）主动从 mailbox 拉取并调用 `ConsumeDeckOnUI`。这样后台完全不需要 dispatcher，不需要 `RunAsync` 唤醒，也就没有“投递的 lambda 晚于析构”的 UAF；timer 同时用作节流 trailing-edge 的节拍器。
4. `DispatcherTimer` 是 UI 线程对象；其 `Tick` token 必须在 UI 拆除路径撤销并 `Stop()`。新增事件 handler 捕获 `this` 时仍要有存活标志/代次；不能只依赖 `m_stop`。若坚持后台 `RunAsync`，每个排队 lambda 必须持有一个可证明覆盖对象生命周期的强持有者，且析构要等待所有已排队工作撤离，不能只 join 读线程。

推荐的纯数据边界：

```cpp
struct DeckMailbox {
    std::mutex mu;
    std::optional<DeckSnapshot> latest;
    uint64_t generation = 0;
    bool dirty = false;
};

class DeckBridgeClient {
public:
    DeckBridgeClient(std::shared_ptr<DeckMailbox> box, std::wstring pipeName);
    ~DeckBridgeClient();                 // Stop()
    void Start();
    void Stop();                         // 幂等；返回后不再有 I/O 线程调用
    bool EnqueueEvent(const DeckEvent&); // 不执行阻塞 I/O
private:
    void IoLoop();                       // 所有句柄/阻塞 I/O 都只在这里
    std::shared_ptr<DeckMailbox> m_box;  // 无 hook*，无 CoreDispatcher
};
```

`WinControlBarHook` 的析构/`SetSite(nullptr)` 顺序应为：`m_stop=true` → 停 timer/撤销新增 token（UI 线程路径）→ `m_deckClient->Stop(); m_deckClient.reset()` → 再处理既有成员。析构函数应幂等，重复 Stop 安全。

### H-02 [blocker] `m_dispatcher` 同步与线程亲和性未解决，启动时机也不成立

计划 §5.3 自己写“由 UI/回调线程写，桥线程读……评审可建议更稳妥的拷贝”，说明这部分仍是开放问题，不能冻结。

**修复**：

- 新桥不读 `m_dispatcher`；采用 H-01 的 UI timer/mailbox。桥可在 `SetSite(non-null)` 的 `Advise` 成功后立即启动，无需等 dispatcher：即使控制中心还没打开，也只更新 mailbox；首次 `ApplyConfigOnUI` 在 UI 线程建 timer 后消费最新快照。这同时消除“首次取不到 dispatcher 就永不启动”的窗口。
- 原始基线既有 watcher/`ScheduleApply` 仍要读 dispatcher。最低限度把“发布 dispatcher”和“后台取用”统一到一个 mutex 保护的 helper：锁内复制到局部 `wuc::CoreDispatcher`，解锁后才 `RunAsync`；或者 UI 线程建立 `winrt::agile_ref<wuc::CoreDispatcher>`，后台 `get()`。若后台线程直接调投影方法，需验证公寓初始化/敏捷性（必要时 `winrt::init_apartment(multi_threaded)`），不要仅凭原始基线“偶尔能跑”推定线程安全。
- `RunAsync` 返回的异步操作要检查取消/异常；调度前先写 dirty/generation，失败时保留可重试状态，不由“下一次快照”碰运气。timer 路径没有此问题。

### H-03 [major] epoch、`m_stop` 复用和旧桥实例

`s_activeHookEpoch` 只让旧实例的 UI 回调早退（`481, 665, 2067`），不会通知旧实例的桥停止。若诊断宿主新建 Hook 但旧对象尚未收到 `SetSite(nullptr)` 或尚未析构：旧客户端可能仍占着名字上唯一的活动管道实例，新 Hook `CreateFile` 一直 `ERROR_PIPE_BUSY`；旧客户端还可能继续向服务端发事件。另 `m_stop` 在 `SetSite(non-null)` 从不清零，同一 COM 对象先 detach 再 attach 永远无法重启 Deck/桥。

**修复**：明确“一进程一活动 Hook”的注册表（静态 mutex + 弱/强句柄列表）；新 epoch 建立时先对旧实例执行幂等 `ShutdownDeck()`（停止 timer/桥、清 UI 记录，不再碰旧树）。`SetSite(nullptr)` 必须同步 stop/join 新桥。不要依赖复用已 detach 的同一对象；若必须支持，显式状态机 `Created→Attached→Detached→Attached`，重置 `m_stop` 前确认上一轮所有 worker 已退出。加“连续注入两次、故意延迟旧对象析构”的 VM 测试。

### H-04 [major] 新代码不能扩大原始基线 `m_config` 数据竞争

§5.6 在 UI timer/任意快照时读 `m_config.enabled`，与 §1.3 的 watcher 赋值并发是未定义行为。建议把配置所有权收敛到 UI 线程：watcher 只在锁内把“新配置已到”的事件/新对象交给 UI，由 UI 线程在 `ApplyConfigOnUI` 开头接管 `m_uiConfig`；后台只读原子开关（可沿用 `g_clampEnabled` 的发布方式）。至少给 `m_config` 加专门的 mutex + UI 快照，不要继续裸读整个含容器的对象。原始基线 `ScheduleApply` 的 detached raw-this 线程若继续保留，也应在清理生命周期时换成可 join 的调度器；至少 Deck 的新线程不得走同一模式。

---

## 3. DeckBridgeClient / 命名管道

### P-01 [blocker] 句柄所有权、Stop 唤醒和读写并发未定义

§5.1 写“写事件用 mutex……失败关闭句柄重连”，§11 写“stop 关闭句柄唤醒阻塞”；同时读线程 `PeekNamedPipe`→`ReadFile`，写线程也可能 `CloseHandle`。这会产生：

- 一个线程在同步 `ReadFile` 上等待时，另一线程 `CloseHandle`：不是受支持的取消方式，可能挂起或访问已关闭/被复用的 HANDLE。失败路径由写线程关句柄、读线程也关，双重关闭可误关刚重连得到的新句柄（数值复用 ABA）。
- `CreateFileW` 对 `ERROR_PIPE_BUSY` 只是普通失败；250 ms 重试能工作但 `Stop` 可能还要等一轮。正常路径是 `CreateFile` 失败区分 `ERROR_PIPE_BUSY/ERROR_FILE_NOT_FOUND/ERROR_ACCESS_DENIED`，`WaitNamedPipeW(name, 短超时)` 或可等待重试。
- `PeekNamedPipe` 返回 `avail>0` 后，必须明确只读 `min(avail, space)`；不能按固定大块同步读而指望一定立即返回。字节流会被任意拆分，循环应容忍短读。
- `PeekNamedPipe` 失败（`ERROR_BROKEN_PIPE/ERROR_PIPE_NOT_CONNECTED/ERROR_NO_DATA`）是断线信号；收到 EOF 时要丢弃半行缓冲。重连成功后不得把旧连接的半帧拼到新帧。
- 遍历读取时没有 `connected` 状态机：何时发 `connected=false`（stop 不发、失败发一次、成功后等首个有效快照还是 CreateFile 成功即发）未定义。

**推荐实现（更简单且无跨线程关句柄）**：整个客户端只有一个 I/O owner 线程，句柄只在该线程打开/读写/关闭；`Start` 创建线程和 stop/wake 事件，`Stop` `SetEvent(stopEvent)` 后 `join`，绝不从 UI/析构线程 `CloseHandle`。`SendEvent` 只把事件放入有界 outbox 并 `SetEvent(wakeEvent)`；I/O 线程负责出队序列化写出。为了同时保证 Stop 不被卡住的 `WriteFile` 拖死，可选：

1. **首选**：以 `FILE_FLAG_OVERLAPPED` 打开，读/写都用 OVERLAPPED + event；等待 `stopEvent`/读完成/写完成，Stop 时 `CancelIoEx(h, nullptr)`，等待完成端口/事件后再在本线程关句柄。代码量比轮询多，但语义完整。
2. **最小可行**：只有 I/O 线程自己调用同步 `ReadFile`（只读 Peek 报告的可用量）和 `WriteFile`；`Stop` 用 stop event 使 `Sleep`/`WaitForSingleObject` 立即醒。此方案仍可能在异常慢的同步写/读上超过有界 join；若采用，必须用 `CancelSynchronousIo(ioThreadHandle)`（不是 `TerminateThread`、不是跨线程 CloseHandle），并在测试里覆盖 Hub 停止读取时 Stop 的有界返回。不要同时保留 `Peek + Sleep(25)` 和另一条写入线程各自碰句柄。

`IoLoop` 骨架：

```cpp
while (!stopRequested) {
    if (!connected) {
        h = ConnectPipe(pipeName); // 串行重试，可被 stop 事件打断
        if (!h) { box->PublishDisconnected(); Wait(stop, retryMs); continue; }
        resetFrameState();         // 丢弃旧连接半帧
    }
    DrainAvailableBytes(h);        // Peek->read min(avail,space)->拆行->严格解析->Publish
    if (!DrainOutboxOne(h)) { CloseOnThisThread(h); box->PublishDisconnected(); }
    Wait(wakeOrStop, kPollMs);     // 不用裸 Sleep，stop 立即返回
}
CloseOnThisThread(h);
```

`Publish` 在 mailbox 锁内做移动/合并后立刻解锁；不能持桥内部锁调用任何外部代码。`Stop` 返回后不再调用 mailbox（或明确 mailbox 与 Hook 解耦，晚到 publish 无害）。

### P-02 [major] UI 线程同步 `WriteFile` 可阻塞界面

§5.3/§5.1 的 `SendEvent` 在 UI 线程组 JSON 后同步写管道。正常本地管道和小事件通常很快，但这不是不阻塞的保证：Hub 被挂起/调试暂停/不读入、管道缓冲累积、服务端持锁，都可能让 `WriteFile` 阻塞；UI 冻结会让拖动卡死。让 `EnqueueEvent` 仅入有界队列即可（事件含 change/commit，体积约百字节）。队列满策略要确定：可丢旧的最多 N 个未发送 change 合并为最新值，commit 不静默丢；入队返回值告知 UI 是否接受。所有写都按完整行串行，绝不让两条事件交错或被截断后接上下一条。

### P-03 [major] 帧上限互相矛盾，快照规模无全局上界

- §4.7：服务端 out/in 缓冲 64 KiB、入站单行 ≤64 KiB；§5.1：C++ 输入 ≤256 KiB。`64 KiB` 是 `CreateNamedPipe` 的建议缓冲区，**不是单帧上限**；写大于缓冲的帧合法，只是分多次完成，读端必须流式拼行。两边必须统一一个明确的 `MAX_FRAME_BYTES`（建议 256 KiB，含/不含换行的定义写清）。
- Hub 仅限制每 Provider ≤16 widgets，Provider 数量没有总量上限（§4.3）。每控件含 label/title/detail/glyph，UTF-8 后单控件可达数百字节；快照很容易超过 64 KiB。建议 Hub 生成快照时限制总控件数（如 64）并验证编码后单帧 ≤ `MAX_FRAME_BYTES`，超限不发送截断 JSON，按明确策略拒绝 publish 或只发可容纳的子集并告知 Hook？更简单：把总 widget 上限作为 API 硬约束。
- Hook 端读行缓冲必须有硬上限；超限进入 discard-until-`\n` 状态，下一行重新开始，不得无限 `std::string` 增长。`connected:false` 心跳/断线通知是短帧，不受影响。
- `detail`/`label` 的“字符数”限制应按 Unicode 码点还是 UTF-16 码元统一，并在 C++ 验证时用同一口径；输入帧上限按编码字节计。

### P-04 [major] 固定无认证管道是本地信任边界，不是隔离边界

`PIPE_REJECT_REMOTE_CLIENTS` 只挡远程 SMB 客户端，不挡同用户的其他本地进程。默认命名管道 DACL 通常允许同用户进程访问；Hook 是客户端，无法验证对端是不是 Hub。后果：恶意/误启动的同用户进程可抢先创建同名管道，向 Renderer 注入任意显示内容（social spoofing）；或连到 Hub 的管道，伪造 `change/commit`。Hub 只校验 provider/widget/instance 来自自身状态，不验证连接者，将来接真实硬件时可能造成幽灵控制。

**建议**：v1 可接受“同用户进程可信”作为书面威胁模型，但要在 ARCHITECTURE/API 写清；若产品化，使用每用户/每会话随机后缀的管道名、Hub 在受限 ACL 的 discovery 中发布名字和一次性 nonce，首帧握手 HMAC/令牌，服务端只接受认证客户端，并考虑 `GetNamedPipeServerProcessId` 辅助校验。不得把 `PIPE_REJECT_REMOTE_CLIENTS` 当作本机认证。

### P-05 [major] 事件至多一次，commit 失败静默丢失

管道不排队/不重放，写失败仅重连。计划在松手时发送最终 `change` 和 `commit`，随后清 `dirtyCommit`；若 Hub 刚好重启或管道 Broken，Provider 永远收不到最终提交，而 UI 已当成功。反之若简单在重连后重发旧 commit，可能重复驱动硬件。需要明确 v1 的语义：

- 最小：文档声明 UI 事件 at-most-once、非可靠；发送失败在 UI 状态保留/标记未提交，并让用户重试或等到下次交互；E2E 不把这类失败算通过。
- 推荐：协议加 `eventId`（每 Hook 会话单调）和 Hub `ack`；Hub 对 `eventId` 幂等去重。Hook 仅对未 ack 的最终 commit 重发（或重连后带新 session 重新提交最新值），change 可丢。ack 同时解决 U-03 的权威回推问题。若认为 v1 范围过大，应明确延后并在测试/文档中列为已知限制，而不是留在当前“失败关闭句柄重连、清 dirty”的隐式丢事件状态。

### P-06 [minor] 轮询延迟与连接活性

25 ms `Peek` + 250 ms 重连在本地通常足够，控制中心拖动体感主要受 33 ms 节流影响；不要同时叠加“每次事件一个 RunAsync”。建议 `IoLoop` 用可等待事件而非裸 Sleep，已合并到 P-01。若 Hub 存活但不再写任何东西，管道没有心跳，Hook 无法区分“空闲”与“卡死”；`connected` 只表示管道曾建立，不表示模型新鲜。v1 可不加心跳，写清即可；Hub 侧最好定时发带 seq 的轻量心跳/最新快照，避免泄漏的 connected=true。

---

## 4. 行插入 / RowDefinition 恢复

### X-01 [major] LIFO 算式本身成立，但恢复逻辑不够严密；优先改成单 DeckHost 行

**先确认成立的部分**。设亮度已插入后 `SlidersGroup` 所在行为 `A`，此时要插 `N` 个 Deck 行：

- 对所有非 Deck 子元素，`r>=A` 的设 `r+N`（其 span 不变）；
- 对 `r<A && r+rs>A` 的只设 `rs+N`；
- 在 `A..A+N-1` 插入 N 条 Auto `RowDefinition`，Deck 行放在这些行；
- 逆操作先移除 Deck 行，再把记录的原 `r`/原 `rs` 写回，最后倒序删除 N 条定义。

在“只有亮度先插入、Deck 后插入、期间没有外部改行/挂载变化、每步不抛异常”的前提下，`+N`/`-N` 算术正确；亮度在最前，所以先移 Deck 再移亮度确实回到原基线。**但计划把这一条件当成了无需验证的事实，且实现结构放大了失败面。**

具体漏洞：

1. `A=Grid::GetRow(sgFe)` 可能大于等于 `RowDefinitions().Size()` 的异常/边界状态。亮度自己有 `sgRow<=Size` 分支；Deck 无条件 `InsertAt(A+k)`，越界会抛 `E_INVALIDARG`/`E_BOUNDS`，而前一步可能已经移了行号。
2. 先移原生行、再插定义、再逐控件建 XAML；中途 `hstring`/控件创建/布局可抛 `hresult_error`、`bad_alloc`。计划没有事务计数或回滚：比如已移 3 个孩子后创建第一个 Slider 失败，清理时 `m_deckRows` 为空、N 又不完整，记录与实际不合。
3. 恢复用 `weak_ref.get()` 只说明对象活着，不说明它仍属于这个 `L1Grid`、仍在预期的 `r+N`。被移除但别处还持有引用的元素也会被改 attached property。必须先验证 `VisualTreeHelper::GetParent(fe)==host`（以及可选的当前行值符合预期）再恢复。
4. 插入时如何排除 Deck 行只写了“不含 deck 行”。首次构建 `m_deckRows` 为空，重建必须先 `RemoveDeckRows`；需用结构不变量强制“Build 仅当无 Deck 行”，否则 Nested Deck 行本身会被当原生行再偏移/记录。
5. 没保存/校验被插入定义的归属与数量。若某个外部操作已移除一条定义，固定 `RemoveAt(A+k)` 会误删别人的定义；若 `m_deckRows` 只有部分，倒序范围也会错。

**更简单可靠的方案：每批 Deck 只占一个宿主行。**

1. 在 UI 外/挂树前构造一个 `Grid host`（或 `StackPanel` 直接作为宿主）及其全部子行；无异常后再动 L1。
2. 只在 `A` 插入 **一条** Auto `RowDefinition`，只对所有非 Deck 原生孩子做一次上面 `N=1` 的偏移，把 `host` 放到 `A`、`ColumnSpan=max(1,colCount)`、`Append` 到 L1。
3. 之后快照增减控件只改 `host` 内的子项；原生行的行号/span 永不再动，也不必为了某个控件更新重建整个 L1 周边布局。视觉上仍可在 host 内用每控件一个 Grid 行。
4. 拆除时只移除 host、恢复一次记录的原值、删除那一条定义。记录集合只有一份，复杂度与控件数无关。亮度和 Deck 可以共用同一个内部 `GridRowLease` helper，各持一份 lease（亮度先、Deck 后，仍 LIFO）；若不重构亮度，Deck 自己实现单行 lease 即可。

单行 lease 的伪代码（UI 线程）：

```cpp
// 先完成可能抛异常的控件构造；此时尚未改 l1。
int at = wuxc::Grid::GetRow(sgFe);
auto defs = l1.RowDefinitions();
if (at < 0 || at > (int)defs.Size()) throw/return; // 或按既定策略夹到末尾，但必须与恢复索引一致
struct Saved { weak_ref<FrameworkElement> fe; int old; };
std::vector<Saved> rows, spans;
try {
    for (each child != host) {
        int r=GetRow(fe), rs=GetRowSpan(fe);
        if (r >= at) { rows.push_back({weak(fe),r}); SetRow(fe,r+1); }
        else if (rs>1 && r+rs>at) { spans.push_back({weak(fe),rs}); SetRowSpan(fe,rs+1); }
    }
    RowDefinition rd; rd.Height(GridLengthHelper::Auto());
    defs.InsertAt((uint32_t)at, rd);
    SetRow(host, at); SetColumnSpan(host,max(1,colCount));
    l1.Children().Append(host);
    m_deckRowLease = { l1, host, at, std::move(rows), std::move(spans) };
} catch (...) { /* 按已执行步骤逆序回滚；只碰仍 parent==l1 的元素 */ }
```

拆除时先 `host.IsHitTestVisible(false);`、把所有 `DeckUiState::alive=false`（阻止 LostFocus/CaptureLost 发事件），再从 children 找到 host 移除；恢复保存值（检查 parent），确认定义索引仍对应本次插入后删除。若完整事务结构太难写，宁可失败后让 Hook 重建整棵 Deck host，也不要留下半恢复的原生行号。

### X-02 [major] 必须做挂载活性检查；现有亮度恢复不可当作必然成立

§5.6 只在 `m_deckUi.empty()` 或布局签名变化时重建。`m_deckUi` 非空只说明我们曾建过控件，不说明它们还挂在当前 L1。ShellHost 可能替换 `L1Grid`/`SlidersGroup` 或重建其 Children。此时 `UpdateDeckWidgetUi` 会继续更新不可见的旧控件；若头像仍持有旧树则内存也滞留。尤其 `brightnessMode=off` 时现有 `customUiDetached` 只检查启用的亮度/footer/custom overlay（`hook_tap.cpp:2350-2355`），完全不覆盖 Deck。

**修复**：每次消费前（或 timer tick 的轻量检查）做 `IsDeckAttachedOnUI()`：

- 保存的 host 非空且 `GetParent(host)==当前 l1`；`m_deckUi.size()==m_deckRows.size()` 且每个 row 的 parent 是 host、`GetRow(row)` 符合预期（若每控件独立行则还查 at+k）；
- `SlidersGroup` 仍在当前 l1、其 GetRow 与记录一致、`RowDefinitions().Size()` 足以覆盖插入区；
- 任一不成立：先把旧状态标 inactive，调用保守清理（只恢复仍 parent==原 host 的元素；旧树已替换时不要恢复新树对象），再基于 `m_deckLatest` 重建，必要时重新 `FindNamedElement` 读当前树。

同时修 `RemoveBrightnessUIOnUI`：只要保存过 host 与偏移记录，就应尝试恢复/清理，而不是要求亮度行仍存在；`m_addedBrightnessRowDef` 和实际插入索引（`Append` 时应记录真实 `Size()-1`）分开。否则 Deck 依赖的亮度基线不可靠。修的是原始基线函数，属于“不改原生亮度行为”的必要边界修补，应在计划 diff 清单里显式列出，而不是藏在“其它逻辑不变”里。

### X-03 [minor] 同名行与字符串签名

每行 `Name("WinControlBar_DeckRow")` 重复。虽然不匹配 `interesting` 列表，程序化设置同名是否被 namescope 接受取决于运行时，且诊断 `m_names` 中多行无法区分。建议唯一名（不含不稳定句柄也可用序号）或只给 host 起一个名字；依靠成员/状态映射识别行。

布局签名由字段用分隔符拼接时，label/title 中可包含分隔符，可能不同布局碰出相同字符串。小规模直接保存 `std::vector<DeckLayoutKey>` 逐项比较即可，或每段长度前缀编码；无需哈希/序列化。

---

## 5. WinUI Slider 交互、状态机与程序化构造

### U-01 [major] 节流/commit 草稿不完整：待发值会丢、键盘可能永不提交

§5.5 的规则同时写了 `dirtyCommit` 与 `commitDirty`，以及“`last change not committed`”的模糊条件；`UpdateDeckWidgetUi` 对 `lastSentValue=def.value?` 自己打问号。按原样实现会出现：

1. **无 trailing flush**。ValueChanged 如果是 `pendingValue` 分支（距上次发送 <33 ms），而用户停止移动，唯一 flush 机会是松手时；键盘方向键调整没有松手/拖动结束，若焦点一直在滑块上，`LostFocus` 不发生 → pending 永不发送或只发了部分中间值，commit 永不发。计划说“最后一次 pending 在松手时 commit 足够”只覆盖鼠标/触摸。
2. **Pending 被远端覆盖**。拖动期间跳过远端写 Value 是对的；键盘输入时 `dragging=false`，下一次 0.5 s/任意快照到来会把 `slider.Value` 写回 `def.value`，尚未发送的 pending 或已发 change 但未 commit 的本地值被抹掉。条件不能只是 `!dragging`，还要看 `hasPending/userDirty/finishing/awaitingCommit`。
3. **LostFocus 不可靠**。点击滑条后焦点可能仍在滑块；程序化设值/远端更新不应置用户脏标记，否则失焦可能把远端值 commit 回去。没有本地修改的单击也不应无条件 commit。
4. **`lastSentValue` 账本语义混用**。它应只表示“最近一次由本端用户交互成功入队发送的 change 值”；远端 apply 不应改它，否则下一次本地比较错误。计划中的问号必须先消除。
5. **发送失败仍清 dirty**：与 P-05/U-03 联动。

**推荐显式状态机（每控件，仅 UI 线程访问）**：

```cpp
struct DeckUiState {
    DeckWidget def;
    Grid row; Slider slider; TextBlock labelText, detailText; FontIcon icon;
    // event tokens (typed + AddHandler)
    bool suppress = false;       // RAII guard around every programmatic value/min/max change
    bool alive = true;
    bool dragging = false;
    bool finishing = false;      // pointer ended; finalize at low priority/next tick
    bool userDirty = false;      // local user-origin value not yet finalized as commit
    bool hasPending = false;
    bool awaitingAck = false;    // optional/recommended: commit sent, waiting authority
    double pendingValue = 0.0;
    double lastSentValue = NaN;
    uint64_t lastSendTick = 0, lastInputTick = 0, interactionGen = 0;
    uint32_t activePointerId = 0;
};
```

建议常量：`kMinChangeIntervalMs = 33`（网络/状态节拍可 40 ms，避免边界抖动），`kKeyboardIdleCommitMs = 200~300`。`GetTickCount64` 单调、64 位回绕可忽略；记录 `lastInputTick`。

| 事件 | 动作 |
|---|---|
| 远端快照 `def` | 更新 def/detail/启用状态；若控件处于拖动/`finishing`/有待发或已发未确认的本地值，不直接覆盖滑块；仅空闲且无用户账本时 `suppress` 下 apply |
| `ValueChanged(e)` | 若 `suppress` 或非 `alive`/非 enabled+online：忽略。否则 `userDirty=true; lastInputTick=now`。距上次发送 ≥33 ms：立即发 `change(e.NewValue)` 并记 `lastSentValue/lastSendTick`，清 pending；否则存 `pendingValue/hasPending`。不在这里 commit |
| Primary PointerPressed | 若有效；记录 pointerId，`dragging=true; finishing=false; interactionGen++`；先处理/放弃键盘遗留（见下） |
| PointerReleased(同 pointer) / CaptureLost / Canceled / 失活丢捕获 | 若 `dragging`：只置 `dragging=false; finishing=true; userDirty` 保持；不要在该事件体内读值发 commit，交给下一次低优先级 finalize（让 Slider 的最后一次 ValueChanged 先完成） |
| finalize（timer/低优先级，同一代且有效） | `v=slider.Value`（夹紧/有限）；若 `hasPending` 或本地有变化：发最终 `change(v)`；发 `commit(v)`；清 pending/`userDirty`/`finishing`，置 `awaitingAck`（若协议有 ack）或进入 U-03 回滚计时；`interactionGen++` 防重复 |
| 键盘 `ValueChanged`（`dragging=false` 且非 suppress） | 同 ValueChanged 记录 `lastInputTick`；timer 在空闲 ≥`kKeyboardIdleCommitMs` 后 finalize（即使焦点未丢）；`LostFocus` 只把空闲等待缩短为下一 tick，不直接重复 commit |
| `LostFocus` | 若 `userDirty && !dragging && !finishing`：请求下一 tick finalize；若仅远端 apply/已 finalize，无动作 |
| 离线/`IsEnabled(false)`/移除/重建 | **先** `alive=false` 或 `interactionGen++`、清 `dragging/finishing/hasPending/userDirty`，再禁用/移除；捕获丢失回调看到无效代次，只清理不发 change/commit |

**节流**：立即发送（leading）+ timer 每 33 ms 检查 `hasPending && delta>=33` 发最新 pending（trailing）。拖动中持续事件每 ≥33 ms 也会走 leading 分支，实际等效于最多约 30 Hz 的最新值；不必区分“键盘操作”标志，`suppress` 已区分程序化设值。松手 finalize 发最终 change（若有 pending或最终值不同）然后 commit 最终值；若用户只是按住没改值则不发无意义 commit。最终值必须有限并夹到 `[Minimum,Maximum]`。

### U-02 [major] 路由事件 handledEventsToo、指针过滤与事件顺序

- `PointerPressed` 用 `AddHandler(..., true)` 是对的，因为 Slider/Thumb 的类处理很可能已把事件标 handled；`PointerReleased`、`PointerCaptureLost`、`LostFocus` 不能只写 `slider.PointerReleased(lambda)` 假定一定回调。全部用 `AddHandler(RoutedEvent, Delegate, true)` 并保存 token，以 `RemoveHandler`/对应撤销 API 退订；只观察，不设 `e.Handled(true)`、不自行 `CapturePointer/ReleasePointerCapture`，不要干扰 Slider 内部拖动。
- C++/WinRT 类型大致为 `wux::UIElement::PointerPressedEvent()`、`PointerReleasedEvent()`、`PointerCaptureLostEvent()`、`LostFocusEvent()`；委托分别是 `wux::Input::PointerEventHandler` / `RoutedEventHandler`。`ValueChanged` 是普通 `RangeBaseValueChangedEventArgs`，用 `event_token` 退订。具体静态方法/命名空间需 SDK 编译确认。
- `PointerPressed` 包含右键、中键、笔/触摸，且可能多点。至少忽略鼠标非左键；记录启动的 `PointerId`，释放需匹配；捕获丢失不分 pointer 但只处理当前活动状态。不要用单个 bool 让第二根手指的 release 提前提交。`PointerCanceled`（手势被系统接管）也应按结束处理或取消；至少不能留下 `dragging=true` 永久拒绝远端值。
- **不要在 PointerReleased/CaptureLost 体内直接 commit**：Slider 的最终吸附/`ValueChanged` 可能在该调用栈之后发生；并且释放捕获常伴随 `PointerReleased`→`PointerCaptureLost`，失焦还可能随后到。用 `finishing` + 下一 tick finalize + `interactionGen` 去重。禁用控件时 `IsEnabled(false)` 自身会引发捕获丢失/失焦，故 U-01 的“先取消代次再禁用”是必须的。
- 所有新事件 handler 做 `try { ... } catch (hresult_error const&) { log } catch (...) {}`，异常不得越过 C++/WinRT 委托边界；日志必须限频，不能每个 tick/每次 ValueChanged 写盘。

### U-03 [major] 乐观值与权威值的回推闭环缺失

§5.6 的“拖动中不接受远端 value，松手后 Provider 回推刷新”少了一个关键情况：**提交后的真实值可能等于拖动前 Hub 已广播的值**。例：Hub 当前 value=40；用户拖到 57，本地乐观显示 57；Provider 收到 commit 后按策略拒绝/量化回 40，调用 `patch(value=40)`。Hub 状态从 40→40 无变化，`state.changed()` 按计划只在变更时广播；Hook 没收到新快照，`dragging` 已是 false，却没有任何 timer 强制把 57 改回 40，滑块将永久显示错误值，直到某个无关字段变化。Provider 如果只每 0.5 s patch 相同值而没有真实变化，也不能指望。

另外，远端快照在键盘 pending 未发送时覆盖本地值，是 U-01 的另一面。

**修复选项（由简到可靠）**：

1. **协议 ack + 权威快照**：每个本地事件带 `eventId`；Hub 接受 change/commit 后回 `ack(eventId, seq)`，对 commit 即使模型数值无变化也回发当前权威快照/回显 `value/detail`。Hook 保存每控件 `awaitingAck` 与发出时的 `eventId/seq`，仅将匹配的权威快照作为最终态应用；过时代理快照不能覆盖尚未完成的交互。这与 P-05 去重/重试共用机制。
2. **最小可行**：commit 成功入队后启动 300~500 ms  reconciliation timer；期间任何带 `seq > sentAtSeq` 的快照可当权威响应应用。超时仍无响应，则把滑块 `suppress` 下恢复到 `st->def.value`（最后一次权威值）并清本地账本/标记未确认；Provider 后来的真实快照再更新。这样至少不会永久停在 57。
3. 不推荐仅靠“Provider 每 0.5 s 推一次”保底：Hub 可能去重相同状态、Provider 可能不实现该节奏，SDK 也允许被动型 Provider。

同时明确：拖动中收到的快照更新 `st->def`（权威数据如 detail/RPM 要实时刷新），但不写 slider/不改 `lastSentValue`；提交确认后以匹配代次的权威 `value` 收尾。若 Provider 在拖动中回传 preview value 与本地略有差异，最终 commit 响应才是结束点。

### U-04 [major] Slider 范围/步进设置顺序、强制转换与 suppress

大坑在“布局签名不变才原地更新”：初始创建新 Slider 时从默认 `Minimum=0, Maximum=100` 开始；新建路径若按计划顺序 `Minimum→Maximum→StepFrequency→Value`，遇到不相交区间会出问题。例如新模型 `min=200,max=300`：先设 `Minimum=200` 时当前 `Maximum=100`，RangeBase 可能抛 `E_INVALIDARG` 或强制把 Maximum 抬到 200/改 Value；`min=-100,max=-50` 则先设 Minimum 没问题但后续顺序在其他组合下同理。应保证每一步 `Minimum<=Maximum`：

```cpp
void ConfigureRange(Slider const& s, double mn, double mx, double step) {
    const double curMin = s.Minimum(), curMax = s.Maximum();
    if (mn > curMax) s.Maximum(mx);          // 先把上界扩到能容纳 mn
    else if (mx < curMin) s.Minimum(mn);     // 先把下界降到能容纳 mx
    else {                                    // 当前区间与新界有交叠：只向外扩
        if (mx > curMax) s.Maximum(mx);
        if (mn < curMin) s.Minimum(mn);
    }
    s.Minimum(mn); s.Maximum(mx); s.StepFrequency(step);
    // 明确 SnapsTo 行为并以实际 s.Value() 为准；StepFrequency 是否与 SnapsTo 默认值配套在 VM 验证
}
```

整个 `Minimum/Maximum/StepFrequency/Value` 设置期用 RAII `suppress=true`，因为范围变化本身也可能强制 Value 并触发 `ValueChanged`。设完 Value 后读取实际 `slider.Value()`（可能被步进/范围强制），不要盲目把请求值当实际值记入发送账本。`suppress` 用普通 bool 而非 RAII 时一旦抛异常就永久为 true（后续真实用户输入全被吞），必须用 guard（若 ValueChanged 是同步的；若是异步/延迟触发需在 VM 实测，不能假设）。

布局签名已包含 min/max/step，变化会重建，这是正确的；仍应确保重建先移除旧事件/状态、对新 Slider 从配置好的区间开始。远端普通更新只写 Value，不应顺手重写 Minimum/Maximum/StepFrequency。

### U-05 [major] 竖向布局能否容纳新行只能真机确认

源码能证明的只是 L1Grid 行定义可插，不能证明外层控制中心会随 L1 增高。`SlidersGroup` 可能处于固定高度/裁剪/分页容器，原有亮度只多一行且用负 margin；新增 N 行后可能被裁切、压住 footer 或超出屏幕。计划只测亮度关闭、单 Provider 单控件、一个分辨率，无法支撑“通用 Renderer”。

**必须在 VM 编译后验证**：亮度 off/on 两种基线；1/2/4/更多控件；不同窗口高度、DPI；离线文案/长文本；切换主题。若不可自然长高，需要设计受约束的可滚动容器或限制可见 Deck 行数（产品决策），不能靠增大 RowDefinition 假定。这个风险不影响先写最小原型，但影响 DoD 与默认上限。

### U-06 [minor] 主题、header 布局与可访问性

- TextBlock/FontIcon 不设硬编码颜色、继承主题是好的；但 `slider.Foreground(nativeSlider.Foreground())` 复制的是当时解析出的 Brush（亮度也这么做），运行时切换 Light/Dark 时它可能不再跟随原生。优先只赋同一 `Style`；若必须复制，订阅 `ActualThemeChanged` 重取或在 VM 实测主题切换，别在计划里直接声称完全主题兼容。
- Header 的 `Auto` 列无上限，64 字符 detail 可把 `*` label 挤到零宽；给 detail 设 `MaxWidth`/比例列或限制文本，label/detail 都设 `NoWrap`、`CharacterEllipsis`（必要时 `MaxLines(1)`）。`StackPanel.Spacing(0)`、`Grid.ColumnDefinitions` 的 `*`/`Auto` 需显式 Append 定义（`GridLengthHelper::FromValueAndType(1.0, Star)` / `Auto()`），计划目前只描述了效果。
- 离线 `L"Provider 离线"` 硬编码中文；现有 App 有本地化（`Loc.T`），v1 可接受但应在文档声明，或由 Hub/资源提供本地化字符串。
- `row.Opacity(0.52)` 与 `IsEnabled(false)` 双重变暗对比度可能过低；保留 AutomationProperties 的 Name/AutomationId 是加分项，离线时最好补 HelpText/状态。

---

## 6. JSON 解析器与协议校验

方向正确：独立、严格、有上限的手写解析器比引入第三方依赖适合注入模块。建议把它保持在约 300~500 行纯标准 C++、无 WinRT/Win32 依赖，单独编译测试。**不要把“自由 DOM”做全；只做严格 tokenizer + typed builder + 严格 SkipValue 即可。**

### J-01 [major] 语法、UTF-8 与 Unicode 细节必须写死

要求至少：

- 顶层单对象、RFC 8259 语法；禁止注释、尾逗号、单引号、`NaN/Infinity`、前导零、`+1`、`.5`、`1.` 等；值后必须是合法分隔符/空白/EOF；整帧仅允许尾随 JSON 空白。
- 原始字节必须是合法 UTF-8；用 `MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, ...)`（或自写严格验证）并处理 4 字节序列，不能复用 `Utf8ToWide` 的宽松模式。原始控制字符 <0x20 未转义即拒绝；字符串外空白只允许 RFC 四种。
- 转义合法集合严格；`\u` 四位必须十六进制。高代理 `D800-DBFF` 必须紧跟 `\uDC00-DFFF` 合成一个标量；低代理单独出现、高代理后不是低代理 → 拒绝。直接 UTF-8 4 字节码点解码为 UTF-16 代理对，escaped surrogate pair 同理；最终 `std::wstring` 中不允许孤立代理。`\u0000` 在 label/detail/glyph 中建议拒绝（避免 WinRT 字符串嵌入 NUL/日志截断歧义）；至少要有明确规则。
- `SkipValue` 必须走同一递归 tokenizer（含深度、字符串、数字、字面量的严格校验），未知字段不能成为绕过入口。深度上限 32 要同时约束对象和数组，且在每个容器入口检查；不靠异常或递归栈保护。
- 重复 key：至少顶层/Widget 对象拒绝重复字段（位图记录已见字段）。`widgets` 中重复 key 拒绝整帧。JSON 不允许 BOM？Hub 不发；客户端可拒绝 BOM（或仅顶层首帧容忍），写清。
- 解析失败绝不抛到 I/O 线程外；每帧 `bad_alloc` 也只丢帧/断开重连，不让析构线程崩。

### J-02 [major] 数字解析/输出必须 locale 无关、有限且防溢出

- 语法通过后，整数语义字段（`proto`、`seq`、`order`）用 `std::from_chars` 按 `uint64_t/int64_t` 解析，检查完整消费、范围、溢出；不要先转 `double` 再窄化。明确 `1.0` 是否算整数（建议拒绝）。`seq` 是 Python 无界 int，C++ `uint64_t` 溢出时拒绝该帧并限频记日志。`order` 校验到与 Hub 一致的范围再存 int。
- 浮点（min/max/step/value）用 `std::from_chars(double)` 或 C locale 的 `strtod_l`；不要 `std::stod`（locale/异常）。拒绝 `!std::isfinite`、溢出、非数值；下溢为 0 可按值域规则处理。范围检查在 double 上做，不把 NaN 传入比较链（`NaN` 所有比较 false 易漏过）。
- 输出事件行：provider/widget 虽由 Hub 正则保证 ASCII 安全，桥仍应做转义/拒绝控制字符作为防御；type 是常量枚举。double 用 `std::to_chars` 最短往返或 `snprintf("%.17g")` 且先设 C locale；绝不可让 CRT 当前 locale 输出逗号。先检查有限，`-0` 是合法 JSON 可保留或规范化为 0。保留足够精度以通过 Hub 量化，别只用 `%.2f`/默认 6 位。整数值可写整数，但不要无条件 `lround` 丢掉小数步进。

### J-03 [major] Schema 与拒绝策略必须从“或”改成确定规则

建议直接选**整帧原子校验**：语法错、版本/字段类型错、重复 key、任一 widget 非法、总量超限 → 整帧拒绝，保持上一份有效模型与 seq/connected 不变，限频记录错误类别；不要接受半份快照，因为 `seq` 表示完整权威视图，删掉一个非法控件会让画面与实际模型不一致且难以诊断。未知字段按 J-01 严格跳过。若产品更想局部容错，也必须规定 seq 是否推进、被丢控件是否隐藏、重复 key 归谁，不能“逐项丢弃或整帧拒绝”。

必须明确的字段/约束：

- 根：`proto` 必须整数 1；`seq` 必须合法无符号整数；`connected` 必须 bool；`connected=true` 时 `widgets` 必须存在 array；`connected=false` 允许最小帧 `{"proto":1,"seq":n,"connected":false}`（`widgets` 缺省空/必须空二选一）。收到 proto≠1 忽略整帧并限频日志，不要猜测兼容。
- 每 widget：`key,provider,title,order,online,id,type,label,glyph,min,max,step,value,unit,detail,enabled` 的必需/可选按 Hub 实际输出固定；`type=="slider"`；provider/id 用 Hub 同款 ASCII 正则并验证 `key == provider + "/" + id`；`title/label/unit/detail` 长度上限、`glyph` 非空/≤8 UTF-8 字节/无控制字符；`order` int 范围；`min<max` 有限、`|...|<=1e6`、`0<step<=max-min`、`value` 有限且夹到范围；bool 字段只接受 bool。
- 重复 provider/id/key、`key` 不一致、未知 `type`：整帧拒绝。v1 只认 `slider`；未来扩展先升 `proto`。
- 总 widget 数（建议常量 64，与 P-03 的帧上限一起定）；C++ 层独立于 Hub 做上限，不能信任网络输入。`title` 未必显示，但仍校验；`order` 若 C++ 结构不使用可跳过类型校验？建议仍校验整个已知 schema，避免 Hub/Hook 结论漂移。
- `seq` 回绕/重连：新连接首帧可接受任意 seq；同一连接内是否拒绝 `seq<=lastSeq` 要写清。管道可靠有序，通常无需靠 seq 去重；若采用 ack 则 seq 用于权威先后关系，不能把 Hub 重启后的小 seq 当旧帧丢弃。
- Hub 发送端负责输出同一 schema；建议把示例/契约测试在 Python 与 C++ 之间共享 JSON fixtures。

---

## 7. 构建、编译与测试

### B-01 [major] 构建脚本的 VS 路径与安装路径不一致

见 §1.5。修复二选一：安装器使用默认 `Program Files (x86)` 路径并验证；或把 bat 改成 `vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath` 找 VS，再 `call "%VSROOT%\Common7\Tools\VsDevCmd.bat" ... || exit /b 1`。后者也支持计划写的 `C:\BuildTools`。保留输出目录/日志/hash；构建失败不得留下旧的同名 DLL 被误当新产物。确认 Windows SDK 的 `winrt/*.h` 与 `windowsapp.lib` 实际随所选组件安装。

### B-02 [minor] 具体编译/运行坑清单

- `hook_tap.cpp` 现未显式包含 `<memory>`、`<chrono>`、`<charconv>`、`<cstdint>`、`<optional>`、`<deque>`；新增 `unique_ptr/shared_ptr/to_chars/from_chars` 的文件应各自显式 include，不依赖 winrt 头传递。
- 动态 `std::wstring` 传 WinRT 字符串属性（`TextBlock.Text`、`FontIcon.Glyph`、`FontIcon.FontFamily` 用 `FontFamily{ hstring }`、`AutomationProperties::SetName/Id`、`FontIcon` 等）通常需显式 `winrt::hstring{ wstr }` 或 `hstring_view`；原始基线只示范了字面量。不要把 `wchar_t*` 生命周期交给异步。
- `FontFamily(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI")` 的 fallback 列表原始基线已用于 footer，沿用可行；FontIcon 用 `FontFamily(L"Segoe Fluent Icons")`；缺字形时 WinUI 可能显示方框而非空白，计划“空白仍可用”未证实，最终示例目视。
- `Grid.ColumnDefinitions`、`RowDefinitions` 是 WinRT 集合，新增 `ColumnDefinition` 后 Append；`StackPanel.Spacing`、`TextTrimming/TextWrapping/MaxLines`、`FontIcon.FontSize/Glyph` 都是投影属性，注意 double/int 类型。`Slider.SnapsTo` 的枚举命名空间/默认值需看本机 SDK 头文件。
- `AddHandler` 的委托类型与普通 typed event 返回 token 的退订 API 不同，勿把两者 token 混用。`PointerCaptureLost`/`LostFocus` 的参数类型不同，用各自 lambda。
- 新建 `wuxc::TextBlock/Slider/FontIcon/Grid/StackPanel` 默认在调用线程创建；必须在 UI 线程，且最好在挂树前完成样式/属性/事件绑定，失败时对象未挂树易清理。不要从桥线程构造任何 WinRT 对象/释放 XAML 强引用。
- 析构若可能发生在非 UI 线程，成员中的 `Grid/Slider/TextBlock/DispatcherTimer` 释放可能触发公寓问题；现有类已有同类风险，但新增成员不应再扩大。至少保证正常拆除在 UI 线程先清空。
- `std::from_chars(double)`、`std::jthread`、`std::to_chars` 浮点重载需确认 VC 工具集版本（VS2022 一般支持）；纯 C++20 已开。

### B-03 [major] 缺 Hook 侧真实编译测试；E2E 矩阵需扩展

计划 §8 全是 Python 主测，只验证 Hub 的 pipe 服务端；`test_bridge.py` 用的是测试客户端，不是我们的 C++ 客户端。`Render` 部分最大的风险恰好在 C++ 解析/状态机/事件顺序，无法靠 Python 单测发现。工具装好后至少新增两套可在克隆机执行的测试：

1. **`deck_protocol_tests.exe`**（只编 `deck_protocol.cpp`，无 WinRT）：合法快照/connected:false/未知字段；所有非法语法、截断多字节 UTF-8、孤立代理、代理对、控制字符、重复 key、`NaN/Infinity/1e999`、整数溢出、超深、超长、超总量；随机字节/变异 fuzz 若干千轮保证不崩不无限增长；round-trip 数字输出在 C locale 下有效且被 Python `json.loads` 接受（`allow_nan=False`）。
2. **`deck_bridge_harness.exe`**（Win32 控制台，用真实 Hub bridge 或最小 Python pipe server）：连接/断开重连收最新帧；拆包到每字节；一次写多帧；超长帧丢弃后下一帧仍可用；断线半帧不污染；Hub 重启 seq 重置；outbox 顺序；Hub 暂停读取时 UI 入队不阻塞、Stop 有界返回；连续 Stop 幂等；多客户端/旧客户端抢占行为。Harness 可在普通进程先测，再进 E2E。

**VM 真机 E2E 必加**（编译完成后才能验证）：

- 拖动：慢拖、快速小步、拖到窗外松手、右键、按住不动、禁用/离线中拖动、拖动中移除 widget、连续两次拖动；断言 change 限频约 30 Hz、最终 change 与 commit 值等于最终 slider 值、无重复 commit、无离线 commit。
- 键盘：方向键/Home/End/PageUp，焦点不离开时能经 trailing/debounce 收到 change+commit；`LostFocus` 不重复提交；远端 apply 不失焦误提交。
- 回推：拖动中/键盘 pending 时远端快照；commit 后实际值等于旧值（U-03）；Provider 不回推时超时回退；管道写失败后重试/未确认标记（按 P-05 方案）。
- 布局：亮度 off/on 共存；多 Provider/多控件；亮度重建、关闭再开控制中心、重新注入、旧 Hook 延迟释放；L1 被替换的活性恢复；竖屏/小窗/高 DPI/长中文 label/detail；Light/Dark 运行时切换。
- 健壮性：Hub 被杀/重启；坏帧/超长帧/半帧后 UI 行为；Hook 日志无每 tick 刷盘；ShellHost 不崩、内存不持续增长。

### B-04 [minor] 日志与异常隔离

桥连接/断开/重连成功、结构重建、首次解析错误可写 `hook.log`；逐次 ValueChanged、每个 33 ms tick、每次重复 Reject 不写。解析错误按类别/时间窗限频并带序号，不记录完整不可信大帧。`LogLine` 已有全局锁并每次开关文件，I/O 线程可低频使用，UI 热路径禁用。所有新线程 loop 顶层 catch，绝不让异常逃出线程函数导致 `std::terminate`。

---

## 8. 更简单可靠的推荐落地方案

### 8.1 推荐组合

1. **mailbox + UI `DispatcherTimer`** 取代“桥回调裸 this + RunAsync”。桥只碰纯数据，UI 每约 33 ms 拉最新快照并同时处理 pending flush/键盘空闲提交/commit 超时；timer 只在首次 UI `ApplyConfigOnUI` 创建，桥在 `SetSite` 成功后即可启动。这样 H-01/H-02 一起消掉，也不需要桥线程初始化 COM。
2. **单 I/O owner 线程**：读、写、重连、关句柄全在同一线程；UI 仅 `EnqueueEvent`。用重叠 I/O + `CancelIoEx` 保证 Stop 有界，或经测试的 `CancelSynchronousIo` 兜底；不要跨线程 `CloseHandle`。
3. **单 DeckHost 行**：对 L1 只插一条 Auto 行、一次偏移；控件更新只发生在 host 内。行记录带 host/定义身份和 parent 校验，清理可回滚，每 tick/每次消费查挂载活性；同时修补亮度移除的恢复前提。
4. **显式交互状态机 + ack/超时回退**：替代草稿式 `suppress/dragging/dirty`；事件全部 `AddHandler(handledEventsToo=true)`，最终化延后到下一 tick；键盘靠空闲 debounce commit；远端 apply RAII 且不改发送账本。
5. **严格 typed JSON + 统一帧上限**：整帧原子拒绝、纯 C++ 独立测试；Hub/Hook 共享 fixture 与总控件上限。

### 8.2 文件 IPC 是否更简单？

不建议作为主通道：

- 快照文件用“临时文件+原子替换”确实简单，读端可定时读；但它没有连接/断开语义，Hub 崩溃后最后快照仍看似有效，必须额外用 mtime/心跳 TTL 推断离线。Hook 仍需解析同一 JSON、加文件锁/共享模式，处理读时替换；延迟等于轮询周期，写入寿命/SSD 唤醒与 ACL 都更麻烦。
- 事件写文件（append log/每事件一文件）需要 outbox 命名、序号、去重、清理、崩溃恢复和“Hub 读到哪”的确认；并发追加与部分行比管道更易出错。两进程同时读写一个文件还要额外锁/原子 rename 协议。
- 命名管道本来就是本机字节流/连接通知原语；正确实现后的复杂度主要在客户端线程所有权，换成文件并不会消除事件状态机、解析器或测试负担。文件可作**离线诊断/测试 fixture**（Hub dump snapshot），不要取代实时控制通道。

另一个可选简化是把出站事件也做成极小的独立单向管道（反向通道），让读/写句柄生命周期分开；但当前单管道全双工完全够用，单 owner I/O 线程已能消除主要竞态，不建议为 v1 增加第二套重连状态机。

### 8.3 建议实施顺序（Renderer 内）

1. 先落纯 C++ `deck_protocol` + harness 测试；固定 schema/上限/拒绝策略。
2. 再落 mailbox + `DeckBridgeClient`（无 UI）+ 控制台 harness；验证重连、Stop、outbox。
3. 在 hook 内先只做“接收快照 → 单 DeckHost 插入一个静态 Slider 行 → 移除”，不绑定复杂交互；编译进 VM，验证亮度 off/on、重开、重新注入、竖向布局。
4. 加程序化远端更新/离线灰显/主题；再加输入状态机、节流、键盘 debounce；最后加 ack/回退语义与全矩阵 E2E。
5. 每一步记录真实编译输出与 hook.log；任何 WinRT API 名称以实际 SDK 编译为准，本评审不能替代。

---

## 9. 对 PLAN 的具体修改清单（Renderer）

- §5.3：删除桥回调捕获 `this`/直接 `RunAsync` 的设计；改为 `DeckMailbox` + UI timer。去掉 `m_dispatcher` “两选一”的开放表述，写死同步/无后台访问方案。细化 `DeckUiState` 字段/状态转换，消除问号与命名不一致。
- §5.1：把 `DeckBridgeClient` 定义成单 I/O owner + outbox + 有界帧；明确 mail box、停止时序、错误码、读缓冲、connected 状态转换。
- §5.4：新增范围设置顺序、RAII suppress、显式列定义、detail 限宽、主题切换注意。
- §5.5：改单 DeckHost 行或至少补齐事务/回滚/父节点校验/定义索引；明确撤销事件 token、取消中交互、finalize 延后、键盘 trailing+debounce。
- §5.6：加入挂载活性检查、pending/awaiting 状态、ack/超时回退；配置读取线程安全。
- §5.7：列全需改函数（ctor/dtor、SetSite、RemoveDeckRowsOnUI、RemoveCustomUIOnUI、ApplyConfigOnUI、RestoreAllOnUI，以及必要时的 RemoveBrightnessUIOnUI、m_config 发布）和顺序；`SetSite(non-null)` 不再依赖已有 dispatcher 启动桥。
- §4.3/§4.6/§4.7/§6：对齐帧/控件上限、认证边界、ack/去重/回推语义；如不做 ack，明确 P-05/U-03 的已知限制并改验收措辞。
- §8/§9：加 C++ harness 测试和本文件 B-03 的 E2E 项；修正构建路径。

## 10. 评审限制

- 本文件是静态评审；未能真实编译 C++/WinRT 片段，也未在 26H2 ShellHost 中验证 Pointer 事件顺序、Slider 强制转换、DispatcherTimer 行为、竖向裁切、主题切换。上述标为“需 VM 验证”的项必须在工具安装后由实际构建/运行关闭，尤其是 U-02/U-03/U-04/U-05。
- 本评审未修改任何源码、脚本、PLAN 或其他评审文件。
