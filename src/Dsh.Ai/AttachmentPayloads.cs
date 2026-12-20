namespace Dsh.Ai;

/// <summary>
/// 随一次 wire 请求上传的 base64 文件（上游 <c>@deepseek-ai/dsh-attachment/types.ts::EncodedFileAttachment</c>）。
/// </summary>
/// <param name="Data">规范 base64 编码的文件字节。</param>
/// <param name="Name">可选展示名；永不被解释为路径。</param>
public sealed record EncodedFileAttachment(string Data, string? Name = null);

/// <summary>
/// 随一次 wire 请求上传的 base64 图片（上游 <c>types.ts::EncodedImageAttachment</c>）。
/// </summary>
/// <param name="MediaType">声明的媒体类型；准入时与解码字节比对。</param>
/// <param name="Data">规范 base64 编码的图片字节。</param>
/// <param name="Name">可选展示名；永不被解释为路径。</param>
public sealed record EncodedImageAttachment(ImageMediaType MediaType, string Data, string? Name = null);

/// <summary>
/// 浏览器提交、由 Host 提交通道接受的内容部件（上游 <c>types.ts::PromptContentPart</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游是闭合联合 <c>text | image(encoded)</c>；本仓按 <c>C031</c> 的约定用 <c>abstract record</c>
/// 表达，只有 <see cref="PromptTextPart"/> 与 <see cref="PromptImagePart"/> 两种子类，
/// 「text 却无 text 字段」这类非法状态在类型层面构造不出来。
/// </para>
/// <para>
/// 它同时是 <see cref="AttachmentAdmissionPart"/> 的子集：上游
/// <c>AttachmentAdmissionPart = PromptContentPart | file</c>，本仓让本类继承该基类，
/// 于是文本/编码图片部件自然也是提交通道输入。
/// </para>
/// </remarks>
public abstract record PromptContentPart : AttachmentAdmissionPart;

/// <summary>纯文本提交部件（上游 <c>{ readonly type: 'text'; readonly text: string }</c>）。</summary>
/// <param name="Text">文本。</param>
public sealed record PromptTextPart(string Text) : PromptContentPart;

/// <summary>编码图片提交部件（上游 <c>{ type: 'image'; mediaType; data; name? }</c>）。</summary>
/// <param name="MediaType">声明的图片媒体类型。</param>
/// <param name="Data">规范 base64 编码的图片字节。</param>
/// <param name="Name">可选展示名；永不被解释为路径。</param>
public sealed record PromptImagePart(ImageMediaType MediaType, string Data, string? Name = null)
    : PromptContentPart;

/// <summary>
/// Host 提交通道的输入部件（上游 <c>types.ts::AttachmentAdmissionPart</c>）。
/// </summary>
/// <remarks>
/// 上游联合为 <c>PromptContentPart | { type: 'file'; attachment: FileAttachmentRef }</c>；
/// 本仓的可实例化子类为 <see cref="PromptTextPart"/>、<see cref="PromptImagePart"/> 与
/// <see cref="AttachmentFilePart"/>。文件收据已经解析为持久引用，图片字节仍待准入。
/// </remarks>
public abstract record AttachmentAdmissionPart;

/// <summary>文件提交部件（上游 <c>{ type: 'file'; attachment: FileAttachmentRef }</c>）。</summary>
/// <param name="Attachment">已解析的持久文件引用。</param>
public sealed record AttachmentFilePart(FileAttachmentRef Attachment) : AttachmentAdmissionPart;

/// <summary>
/// Host 已完成图片准入的提示内容（上游 <c>types.ts::AdmittedPromptContentPart</c>）。
/// </summary>
/// <remarks>
/// 上游联合为 <c>text | image(durable ref) | file(durable ref)</c>；每个附件都已是持久引用，
/// 线调用方不可能借此引用自己未上传的字节。本仓用闭合 <c>abstract record</c> 的三个子类表达，
/// 「image 却带上传字节」在类型层面不可表达。
/// </remarks>
public abstract record AdmittedPromptContentPart;

/// <summary>已准入的纯文本部件（上游 <c>{ type: 'text'; text }</c>）。</summary>
/// <param name="Text">文本。</param>
public sealed record AdmittedTextPart(string Text) : AdmittedPromptContentPart;

/// <summary>已准入的图片部件（上游 <c>{ type: 'image'; attachment: ImageAttachmentRef }</c>）。</summary>
/// <param name="Attachment">持久规范化图片引用。</param>
public sealed record AdmittedImagePart(ImageAttachmentRef Attachment) : AdmittedPromptContentPart;

/// <summary>已准入的文件部件（上游 <c>{ type: 'file'; attachment: FileAttachmentRef }</c>）。</summary>
/// <param name="Attachment">持久文件引用。</param>
public sealed record AdmittedFilePart(FileAttachmentRef Attachment) : AdmittedPromptContentPart;
