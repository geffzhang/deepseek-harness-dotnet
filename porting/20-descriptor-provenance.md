# 20 — descriptor 的来源：registry ＋ generator 产出形态

**产出日期**：2026-11-22
**目的**：补齐 `19-gateway-endpoint-tables.md` 第四节列出的最后一个未知——
**上游的 `InvocationDescriptor` 从哪来，本仓能不能不写 8529 行的代码生成器。**

---

## 一、结论先行

**不能完全替代，但有一个可接受的降级路径。**

| 能力 | 需要生成器？ | 没有生成器时能否保留 |
|---|---|---|
| 方法名／namespace／端点的枚举 | **否** | ✅ 可从 `@Remote` 标记读（`remoteMethods()`） |
| 参数的**名字**与**顺序** | **是** | ⚠️ 只能靠 `design:paramtypes` 或手写标注 |
| 参数的类型校验（Zod schema） | **是** | ⚠️ 退化为 `src-json` 的"JSON 安全"检查，**不校验形状** |
| 返回值类型校验 | **是** | 同上 |
| 二进制字段（`Uint8Array` 等） | **是**（`strict` codec） | ❌ **丢失**（`src-json` 无 encode/decode 钩子） |
| `T \| undefined` 与"缺失"的区分 | **是**（`acceptsUndefined`） | ❌ **丢失** |
| 参数级 JSDoc 与源码位置 | **是** | ❌ 丢失 |

**⇒ 结构性差异必须登记**：没有生成器 = 只有 `src-json` codec = **丢掉二进制与三态语义**。
这不是"实现得糙一点"，而是**能力缺失**，必须作为一条 `C` 编号写进差异账。

---

## 二、registry：一个包产出的原子单元

### 2.1 `TypertContribution` —— 注册的唯一形状

```ts
interface TypertContribution {
  readonly package: string
  readonly face: 'host' | 'client'
  readonly schemas: readonly TypertSchemaFactory[]   // Zod 工厂
  readonly model: TypertPackageModel                 // 反射元数据（service/event/object）
  readonly invocations: readonly InvocationDescriptor[]   // ← descriptor 在这里
}
```

**⚠️ 一个包一次注册、一次撤回**（`register()` 返回 `TypertDisposer`）。
这个"原子性"很重要：半个包的 descriptor 出现在表里，比完全没有更糟——
调用方会看到一部分端点可用、另一部分 `definition-unavailable`。

### 2.2 registry 的七个方法（`TypertRegistryContract`）

| 方法 | 用途 |
|---|---|
| `register(contribution)` | 原子注册，返回 disposer |
| `get(key)` / `resolve(key)` | 按 key 取 schema；`resolve` 缺失时抛 |
| `list(filter?)` | 按 package/face 枚举 schema |
| `getPackage(name, face?)` / `listPackages(filter?)` | 取包模型 |
| `toJSONSchema(key, params?)` | **Zod → JSON Schema**（给模型看工具签名用） |

**⚠️ `toJSONSchema` 是这条链真正的用途之一**：模型要看到工具的 JSON Schema 才能正确调用。
这意味着**没有生成器就没有准确的工具签名**——不是"能用但不好看"，而是"模型调不对"。

---

## 三、`InvocationDescriptor`：15 个字段的完整契约

```ts
interface InvocationDescriptor {
  readonly id: string                    // 全局稳定身份：`${package}#${endpoint}`
  readonly service: string               // 承载的 Cordis service key
  readonly namespace: string             // 线上命名空间（默认 = service key）
  readonly method: string                // 公开实例方法名
  readonly implementation?: string       // 导出名与实现名不同时的实现成员
  readonly mode?: 'stream'               // 缺席 = 一元
  readonly invocation: { kind: 'direct' } | { kind: 'context', context, wire, codec }
  readonly scope?: { context, wire }     // 一个 direct lookup 参数的消费型 Context 投影
  readonly parameters: readonly InvocationParameterDescriptor[]
  readonly uplink?: { codec }            // 来自 `RemoteStream<Out, In>` 的 `In`
  readonly cancellation?: { parameter: 'signal' }
  readonly result: TypertCodec
  readonly description?: string
  readonly sourceLocation?: { file, line, column }
}
```

### 3.1 三个字段是"生成器专属"的

| 字段 | 为什么非得生成 |
|---|---|
| `parameters[].wire` / `name` / `codec` | 参数名在运行期**不可用**（TS 类型擦除），只能编译期读 AST |
| `acceptsUndefined` | `T \| undefined` 与 `T` 在运行期**完全一样**，必须编译期判定 |
| `uplink.codec` | `RemoteStream<Out, In>` 的 `In` 是**类型参数**，运行期不存在 |

**⚠️ 第一条是最硬的**：`parameters` 的顺序与名字，运行期无法从函数对象上读到
（`Function.length` 只给个数，`toString()` 给的源码不可靠）。
**这是本仓若走运行期反射必须付出的第一笔代价**——只能要求调用方手写参数声明。

### 3.2 `cancellation` 的位置很讲究

```ts
readonly cancellation?: { readonly parameter: 'signal' }
```
注释：*"Transport cancellation injected after business parameters instead of entering wire args."*

**⚠️ 取消信号进参数列表、但不进线上 args。** 这与 `uplink` 的处理一致（
"the method reads the items through `RemoteInvocation.uplink()`, so nothing enters the parameter list"）。
**⇒ 上游的原则是：线上一律只有业务数据，一切机制性的东西（signal / uplink）走旁路。**

### 3.3 两种 codec：`strict` vs `src-json`

```ts
type TypertCodec =
  | { mode: 'strict'; typeSymbol: string; decode?: (v) => unknown; encode?: (v, writeBytes) => unknown }
  | { mode: 'src-json' }
```

| 能力 | `strict` | `src-json` |
|---|---|---|
| JSON 安全校验 | ✅ | ✅（只判"是不是无损 JSON"） |
| 类型特定解码 | ✅（`decode`） | ❌ |
| 二进制字段 → 结果附件 | ✅（`encode` + `writeBytes`） | ❌ |
| 类型身份（`typeSymbol`） | ✅ | ❌ |

**⚠️ 这是"降级路径"的实质**：`src-json` 能跑通纯 JSON 的 RPC，但
**二进制（图片、文件、音频）与类型身份全部丢失**。本仓若要传附件，就不能只走这条路。

---

## 四、generator 的产出形态（实际读了 emitter）

### 4.1 每个包产出四个文件

```
<pkg>/lib/typert.host.js       ← Host 侧
<pkg>/lib/typert.host.d.ts
<pkg>/lib/typert.client.js     ← Client 侧
<pkg>/lib/typert.client.d.ts
+ 若含 Remote 方法：
  typert.remote-client.js / .d.ts / .d.ts.map
```

**⚠️ 每侧各一份。** `face: 'host' | 'client'` 不是运行时切换，而是**两个独立编译的产物**。
这也解释了 registry 为什么按 face 过滤——两个程序各自注册自己那一份。

### 4.2 产出的模块形状（emitter 的模板）

```js
export const TYPERT = {
  package: "…",
  face: "host",
  schemas: [ { name: "…", create: … } ],      // Zod 工厂，懒物化
  get invocations() { return $remote.descriptors },   // 懒组装
  model: { services: [...], events: [...], objects: [...] },  // JSON.stringify 的元数据
}
```

**三个观察**：

1. **`invocations` 是 getter，不是字段**——descriptor 在**首次访问**时才组装
   （`createTypertRemoteInfo` 的 `resolve()` 缓存 `Index`）。这是为了不让"加载模块"
   就构造一堆 Zod 解析器。
2. **`schemas` 是工厂数组**（`create: …`），不是 schema 实例——同理，按需物化。
3. **`model` 是 `JSON.stringify` 出来的纯数据**——它给 `toJSONSchema` 与文档用，
   与运行期的 descriptor 是**两套独立信息**（一个给机器调，一个给人/模型看）。

### 4.3 descriptor 的最终组装（`remote-info.ts`）

```ts
const descriptor = {
  ...definition,
  id: `${this.spec.package}#${endpoint}`,
  namespace,                                   // 从 endpoint 切
  method,                                      // 从 endpoint 切
  parameters: definition.parameters.map(p => ({ ...p, wire: p.wire ?? p.name })),
  result: definition.result.description === undefined ? definition.result : new ResultValue(definition.result),
}
```

**⚠️ `id` 的格式是 `${package}#${endpoint}`，`namespace`/`method` 都由 endpoint 切分得出。**
这意味着 `spec.methods` 的键**必须**是 `<ns>/<method>` 形式——生成器与运行期靠这个约定对齐。

---

## 五、generator 的规模分布（为什么它这么贵）

| 文件 | 行数 | 职责 |
|---|---|---|
| `analyzer.ts` | **3468** | TypeScript AST 分析 → compiler-independent `TypeGraph` |
| `emitter.ts` | 1234 | TypeGraph → 源码文本 |
| `cordis-catalog.ts` | 1069 | Cordis service/event 目录发现 |
| `model.ts` | 447 | TypeGraph 的类型模型 |
| `renderer.ts` | 365 | TypeGraph 渲染与遍历 |
| 其余 6 个 | 880 | tsdown 插件、产出守卫、工作区、工具 schema |

**⚠️ `analyzer.ts` 占了 41%**，因为它的工作是把 TS 类型系统搬进一个**与编译器无关的图**
（`TypeGraph`）。`renderer.ts` 的注释点明这个设计意图：
*"Emitters use this module instead of reaching back into TypeScript AST nodes."*

**⇒ 这个设计是可借鉴的**：AST → 中间图 → 文本，三段分离。
但它也说明**成本主要在前端分析，不在生成**。

---

## 六、对本仓的判断（核心结论）

### 6.1 三条可选路径

| 路径 | 成本 | 代价 |
|---|---|---|
| **A. 移植生成器** | 极高（8529 行 + TS 编译器 API） | 无（但依赖 TS 生态，与本仓 C# 技术栈不符） |
| **B. 手写 descriptor** | 中（每个 Remote 方法手写一个声明） | 参数名/类型靠人保证；易漏、易与实现脱节 |
| **C. 运行期反射 + 显式标注组合** | 低-中 | 参数名靠特性标注；**codec 只能 `src-json`** |

**实测确认**：`analyzer.ts` 文件头 `import ts from 'typescript'`，且注释写明
*"Programs, symbols, and syntax nodes remain extraction-only implementation details"*
—— 它深度依赖 TS 编译器 API（Program / Symbol / SyntaxNode）。

**⚠️ 路径 A 在本仓不可行**——本仓是 C#，上游是 TS。`TypeScript AST 分析`这件事
在 C# 侧没有对应物（C# 有 Roslyn，但那是分析 C# 源码，不是 TS）。

### 6.2 建议路径：C，并接受明确的降级

**理由**：本仓的 Remote 方法与上游不是一一对应的（只移植其中一部分），
而 C# 有 `System.Text.Json` 的源生成器（`JsonSerializerContext`）——
**它恰好能完成"编译期生成序列化元数据"这件事**，只是不生成 `InvocationDescriptor` 本身。

**实测支撑**：本仓**已经在用 `JsonSerializable` 源生成**（`Dsh.Session/JsonSerializable.cs`、
`SessionEventSnapshot.cs`、`SessionEventValidation.cs`），所以"用源生成补回类型校验"
不是新引入的机制，是既有做法的延伸。

**具体形状**：
1. `InvocationDescriptor` 在 C# 里做成 record（照抄 15 个字段）；
2. 每个 Remote 方法**手写一个 `static` descriptor**（路径 B 的少量代价）；
3. 参数 codec 用 `JsonTypeInfo<T>`（源生成的），**这能补回"类型校验"**；
4. **二进制附件单独设计一条通道**（不指望 `strict` codec 的 `writeBytes` 等价物）。

**⇒ 与上游的三条结构性差异，必须登记**：
- `C###` 缺 `acceptsUndefined`（C# 的可空引用类型在运行期也不可靠，同病）
- `C###` 无 `strict` codec 的 `encode/decode` 钩子（二进制走独立通道）
- `C###` `parameters` 由手写声明提供，不由自动化工具生成（易与实现脱节，需守卫判据）

### 6.3 一条关键的守卫判据

**手写 descriptor 会与实现脱节**——这是路径 C 最大的风险。必须有一条判据：
> **每个 `[Remote]` 标注的方法，都必须有一个与之参数列表一致的 descriptor；
> descriptor 的参数个数与顺序必须与方法的可调用参数一致。**

这条判据用反射就能写（方法参数列表 vs descriptor.parameters），
**不需要生成器，但能挡住"加了参数忘了改 descriptor"这类最常见的错**。

---

## 七、仍未读的部分

| 项 | 规模 | 影响 |
|---|---|---|
| `client/stream-client.ts` 等 Client 侧载具 | 未计 | 双向载具的 Client 半未读 |
| `access.ts` | 172 行 | `decide()` 的决策模型只看了调用点 |
| `analyzer.ts` 内部 | 3468 行 | 只看了它的产物 `TypeGraph` 的形状，没读分析逻辑 |

**这三项都不阻塞"要不要动工"的判断**，但会阻塞工时估算。

---

## 八、总结

1. **registry 的形状是"一包一次原子注册"**，descriptor 躺在 `contribution.invocations` 里。
2. **descriptor 的 15 个字段里，有 3 个是生成器专属**（参数名/codec、`acceptsUndefined`、
   `uplink.codec`），因为它们在运行期被类型擦除。
3. **generator 的产出是"每包每 face 一份 TYPERT 常量"**，`invocations` 是懒组装的 getter。
4. **本仓不能移植生成器**（TS AST 分析在 C# 侧无对应物），
   应当走"手写 descriptor + `System.Text.Json` 源生成"的组合，**并接受三条明确的降级**。
5. **手写 descriptor 的最大风险是脱节**，必须配一条反射判据兜住。

**建议的下一步**：把 §6.2 的三条降级写成正式的 `C` 编号登记进差异账，
再决定载具是否动工。**在那之前不建议写任何载具代码**——因为载具的形状
（`wireStream` 两个方法）已经清楚了，真正不确定的是 descriptor 这一层。
