using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiTextTests
{
    [Test]
    public void ProviderFailuresUseTheirSpecificUserMessages()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AiText.Error(new AiException(AiFailure.Configuration)), Is.EqualTo(Strings.AiAddressInvalid));
            Assert.That(AiText.Error(new AiException(AiFailure.Authentication)), Is.EqualTo(Strings.AiKeyProblem));
            Assert.That(AiText.Error(new AiException(AiFailure.Model)), Is.EqualTo(Strings.AiModelProblem));
            Assert.That(AiText.Error(new AiException(AiFailure.Limit)), Is.EqualTo(Strings.AiLimit));
            Assert.That(AiText.Error(new AiException(AiFailure.Response)), Is.EqualTo(Strings.AiResponseProblem));
        });
    }

    [Test]
    public void OperatingSystemAndTransportFailuresUseSafeUserMessages()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AiText.Error(new Win32Exception(5)), Is.EqualTo(Strings.AiKeyProblem));
            Assert.That(AiText.Error(new HttpRequestException()), Is.EqualTo(Strings.AiConnectionProblem));
            Assert.That(AiText.Error(new IOException()), Is.EqualTo(Strings.AiConnectionProblem));
            Assert.That(AiText.Error(new OperationCanceledException()), Is.EqualTo(Strings.AiConnectionProblem));
            Assert.That(AiText.Error(new JsonException()), Is.EqualTo(Strings.AiResponseProblem));
        });
    }

    [Test]
    public void RequestFailureFilterRecognizesMalformedProviderReplies()
    {
        Assert.That(AiText.IsRequestFailure(new JsonException()), Is.True);
        Assert.That(AiText.IsRequestFailure(new FormatException()), Is.True);
        Assert.That(AiText.IsRequestFailure(new ArgumentException()), Is.False);
    }
}
