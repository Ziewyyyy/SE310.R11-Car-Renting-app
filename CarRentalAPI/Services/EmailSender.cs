using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace CarRentalAPI.Services;

public sealed class EmailOptions
{
    public string Host { get; set; } = "smtp.gmail.com";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "RENTO";
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody);
}

public sealed class SmtpEmailSender : IEmailSender
{
    private readonly EmailOptions _options;

    public SmtpEmailSender(IOptions<EmailOptions> options)
    {
        _options = options.Value;
    }

    public async Task SendAsync(string to, string subject, string htmlBody)
    {
        var from = string.IsNullOrWhiteSpace(_options.FromAddress)
            ? _options.Username
            : _options.FromAddress;

        using var message = new MailMessage
        {
            From = new MailAddress(from, _options.FromName),
            Subject = subject,
            Body = htmlBody,
            IsBodyHtml = true
        };
        message.To.Add(new MailAddress(to));

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            EnableSsl = true, // Gmail dùng STARTTLS ở cổng 587
            Credentials = new NetworkCredential(_options.Username, _options.Password)
        };

        await client.SendMailAsync(message);
    }
}