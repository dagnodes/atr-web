using ATR.Web.Platform.Paging;
using ATR.Web.PlatformModel.Types;

namespace ATR.Web.Tests;

/// <summary>The paging contract's check of <c>limit</c> by itself. EndpointTests has the 400 an endpoint answers
/// with.</summary>
[TestFixture]
public sealed class PageParametersTests
{
    [TestCase(null, 50)]
    [TestCase("1", 1)]
    [TestCase("50", 50)]
    [TestCase("100", 100)]
    [TestCase("007", 7)]
    public void ALimitInsideTheRangeIsThePageSize(string? limit, int pageSize)
    {
        var errors = new List<ResponseError>();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(PageParameters.ReadLimit(limit, errors), Is.EqualTo(pageSize));
            Assert.That(errors, Is.Empty);
        }
    }

    [TestCase("0", "InclusiveBetween")]
    [TestCase("101", "InclusiveBetween")]
    [TestCase("999999999", "InclusiveBetween")]
    [TestCase("", "NotAnInteger")]
    [TestCase("abc", "NotAnInteger")]
    [TestCase("-1", "NotAnInteger")]
    [TestCase("+5", "NotAnInteger")]
    [TestCase(" 5", "NotAnInteger")]
    [TestCase("5.0", "NotAnInteger")]
    [TestCase("10,20", "NotAnInteger")]
    [TestCase("1000000000", "NotAnInteger")]
    [TestCase("٥", "NotAnInteger")]
    public void ALimitOutsideTheFormIsOneErrorAgainstItsFieldAndIsNotClamped(string limit, string errorCode)
    {
        var errors = new List<ResponseError>();
        _ = PageParameters.ReadLimit(limit, errors);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].ErrorCode, Is.EqualTo(errorCode));
            Assert.That(errors[0].FieldName, Is.EqualTo("Limit"));
        }
    }

    [Test]
    public void TheDocumentStatesTheRangeTheCheckAccepts()
    {
        var limit = PageParameters.LimitSchema();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limit.Minimum, Is.EqualTo("1"));
            Assert.That(limit.Maximum, Is.EqualTo("100"));
            Assert.That(limit.Default!.GetValue<int>(), Is.EqualTo(PageParameters.DefaultLimit));
            Assert.That(PageParameters.CursorSchema().MaxLength, Is.EqualTo(CursorCodec.MaxLength));
        }
    }
}
