namespace Dsh.Session.Persistence.Tests;

/// <summary>稳定错误词汇与修订令牌（上游 <c>storage-contract.spec.ts</c> 的两个 describe）。</summary>
public sealed class PersistenceErrorsTests
{
    /// <summary>每个错误都带稳定的文案与会话 id。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游一条用例里断言了 8 个 <c>name</c> + 8 个 <c>message</c>。</b> 本仓的 <c>name</c>
    /// 那一半换成类型断言——类型比字符串更不容易漂（改类名会编译失败，改字符串不会）。
    /// </para>
    /// <para>
    /// <b>文案里的引号与冒号位置是契约。</b> 上游把它们拼成
    /// <c>session "&lt;id&gt;": &lt;op&gt; ...</c>，冒号在 id 之后、操作之前；
    /// 交换一下就成了另一句话，而日志清理脚本正是按这个形状匹配的。
    /// </para>
    /// </remarks>
    [Fact]
    public void CarriesStableMessagesAndTheSessionId()
    {
        var id = new SessionId("errored");

        var notFound = new SessionPersistenceNotFoundException(id);
        Assert.Equal("session \"errored\" not found", notFound.Message);
        Assert.Equal(id, notFound.SessionId);

        var exists = new SessionAlreadyExistsException(id);
        Assert.Equal("session \"errored\" already exists", exists.Message);
        Assert.Equal(id, exists.SessionId);

        var owned = new SessionAlreadyOwnedException(id);
        Assert.Equal("session \"errored\" is already owned by an active write handle", owned.Message);
        Assert.Equal(id, owned.SessionId);

        var readOnly = new SessionReadOnlyException(id, "append");
        Assert.Equal("session \"errored\": append is not available on a read handle", readOnly.Message);
        Assert.Equal("append", readOnly.Operation);

        var lost = new SessionOwnershipLostException(id);
        Assert.Equal("session \"errored\": write ownership was lost; close this handle and reopen", lost.Message);

        var closed = new SessionHandleClosedException(id, "flush");
        Assert.Equal("session \"errored\": flush on a closed handle", closed.Message);
        Assert.Equal("flush", closed.Operation);

        var cause = new InvalidOperationException("detail");
        var corruption = new SessionPersistenceCorruptionException("bad log", cause);
        Assert.Equal("bad log", corruption.Message);
        Assert.Same(cause, corruption.InnerException);

        var unsupported = new SessionFormatUnsupportedException("refused");
        Assert.Equal("refused", unsupported.Message);
        Assert.Null(unsupported.Location);
    }

    /// <summary>修订令牌是名义类型，但运行时值不变。</summary>
    /// <remarks>
    /// <b>上游断言 <c>SessionPersistenceRevision('rev:1') === 'rev:1'</c>。</b>
    /// 那是打名义类型的副产品；本仓用 struct 包一层，等价断言是"文本原样、相等按序数"。
    /// 顺便钉住"两个相同文本的修订相等"——缓存键就靠这一条。
    /// </remarks>
    [Fact]
    public void BrandsTheBackendTokenWithoutChangingItsRuntimeValue()
    {
        var revision = new SessionPersistenceRevision("rev:1");

        Assert.Equal("rev:1", revision.Value);
        Assert.Equal(revision, new SessionPersistenceRevision("rev:1"));
        Assert.NotEqual(revision, new SessionPersistenceRevision("rev:2"));
    }
}
