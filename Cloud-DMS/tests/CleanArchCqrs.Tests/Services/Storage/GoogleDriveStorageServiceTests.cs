using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Services.Storage;

public sealed class GoogleDriveStorageServiceTests
{
    // Service account JSON hợp lệ về hình thức; private_key là RSA 2048-bit tự sinh trong test.
    // GoogleCredential.FromStream không gọi mạng nên dựng được offline.
    private const string ServiceAccountConfigJson = """
        {
          "type": "service_account",
          "project_id": "test-project",
          "private_key_id": "key-id-test",
          "private_key": "-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQCxe05ExBqWH1L4\n7BaCVJGoPbEKF54NAy7Mqa5jF3pjXdakudk25a6qS4h952V2w7vhhThTjtNmLYED\nj5lCUMqf3j0mGlIVErCYv6FtV1HjLBHiZ+B6f+qfYgql5WmIK+Dsbs8OwebPO0h9\nGzARBtdotCE6zDHIZcwwS5e5uEA2GzsibI5mdoF35Aw/JDujxKP6CnUYIfzchW2s\nNeIaq1ZESYucOBAVEUqMO1wWDyWOxSzqXorbeiHL6MzZGsgj1D0f+3xg3375OLKb\nyMop6oYA5RQWNIBhmBmnOqjv0mJrJsn2hL4AizF6YH6uoCV0yEvxNL/rorNqaKah\nt/+OgsWpAgMBAAECggEAEy9DGf2RKqRS65eYhMjHsGYPwKmmIt2y1bprQGiZqQtM\nEAULWOrprxyIUeS9A+IbSWDFQon8Ka22RghkDoYtauvC1B8w+3hoWLCRLmCrmDjr\nq3ujSRaR6d3XDRDv8AFfOCtvrBaTYJf1yVkyoEqLJxUeiOyo3nK7iEZpjZCgN0Da\nX/rML99oIhBOWV3mlGfGWy8VJCnuyCO/6d8ufT7LYFMUaqjT+JxqptN0sqO2RvJ9\nPM/jFIJDCNT3T4sRDi4gqX0g1vWA1ZJ63/N1p4+KzdBsChZqh9a923vOl9vS/Uvy\nYrvDeoI/wMYBI6HpxrjzlHtebfVFhG4NODzWUy0UoQKBgQD5842bb7FCNtHBvPV9\nUoWLjVR2f6VrUcP1CJFCYkgPVM4jlaJVoZXa3GQGxwmJkzYJev82Uz2gVftcfkNz\nJAP9agUihMIk0v6KTEK5kLr0l8szd5lWNLTMq+x7m6nVOKfkJRFIlc3MNhuhO/xz\nEPyXCXCRShfwDoJ1+E4grv5oCQKBgQC1xs2iJEAN7r1c5o2yGLJ1UjhXzODVPgkU\nX1KGfXqBHdILoxKKkSxCZM2SIhDo4Zk5GO/XjRbFv1cO3ZSo81JMb5aaU0hUyOVs\nHGVHthfKRwwWXToCovlmiBEwN97a+BLCgXOYdctJDUJMRVy7N0e0cB49Nabg8rFE\nMB4AwE6YoQKBgQCePg5x0MWlSPWFNW8qF1uK3UATAX8lsY9hCzqDj5tVcXhMWQh8\nNB+efxcon0wveC6m0+LNbue+IZFQnnNvaubHwh5cGzaaf6Y8wkkgGDv0bEFuZRKD\n3Dx2s4W1P/jGj+bi7oDBtm2jEsJtUn/iDWgM6yIEKad8CIOZ0kkMMh3ImQKBgCrY\n6a/Gi7K9C7XSQqQwXiB5eP55NKYPMWSz82fwO+gjd1d24O/4uE4OJMbFcOb0BoIG\n9sIAZ9XE/GhsopYQhN2vj/hgmTQjBrEtIFJ/AayUgqzi3MGyWMdqW2LaSJWk1Ac1\nLGJLoddeYLpJv0oCBczqgLY851Eu48oG7YuPyPcBAoGAW0padb+gGBP5Vt/sJepL\nd9RPakcD8N3Q9Xtyeg01aG7/9EChIufdEwr5BTaZVrvNXVko6HgT02s7n7ygS8Uz\n7r6IFV8jT2YEZlRUfoTD033pABR/jnQi2ZIRwB0RynjsJzBBDKlGRl6uHP9xiB8q\nLTkeiGxC7WdYaBiT/le6QBc=\n-----END PRIVATE KEY-----\n",
          "client_email": "test@test-project.iam.gserviceaccount.com",
          "client_id": "123456789",
          "auth_uri": "https://accounts.google.com/o/oauth2/auth",
          "token_uri": "https://oauth2.googleapis.com/token",
          "auth_provider_x509_cert_url": "https://www.googleapis.com/oauth2/v1/certs",
          "client_x509_cert_url": "https://www.googleapis.com/robot/v1/metadata/x509/test%40test-project.iam.gserviceaccount.com"
        }
        """;

    [Fact]
    public void BuildUploadRequest_BatSupportsAllDrives()
    {
        var sut = new GoogleDriveStorageService(ServiceAccountConfigJson);
        using var stream = new MemoryStream(new byte[] { 1 });

        var request = sut.BuildUploadRequest(stream, "a.txt", "text/plain", "parent-id");

        Assert.True(request.SupportsAllDrives);
        Assert.Equal("id, name, size", request.Fields);
        Assert.Equal(new[] { "parent-id" }, request.Body.Parents);
    }

    [Fact]
    public void BuildUploadRequest_KhongCoParent_ThiParentsLaNull()
    {
        var sut = new GoogleDriveStorageService(ServiceAccountConfigJson);
        using var stream = new MemoryStream(new byte[] { 1 });

        var request = sut.BuildUploadRequest(stream, "a.txt", "text/plain", null);

        Assert.Null(request.Body.Parents);
    }
}
