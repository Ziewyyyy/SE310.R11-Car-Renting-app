using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Linq;
using CarRentalAPI.Models;
using CarRentalAPI.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;

namespace CarRentalAPI.Services;

public sealed class UserProfileService : IUserProfileService
{
    private readonly IUserProfileRepository _repository;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IDataProtectionProvider _identityProtection;

    public UserProfileService(
        IUserProfileRepository repository,
        IPasswordHasher<User> passwordHasher,
        IDataProtectionProvider identityProtection)
    {
        _repository = repository;
        _passwordHasher = passwordHasher;
        _identityProtection = identityProtection;
    }

    public async Task<UserProfileResult> GetProfileAsync(Guid userId)
    {
        var user = await _repository.FindByIdAsync(userId);
        if (user is null)
        {
            return new UserProfileResult((int)HttpStatusCode.NotFound, "Không tìm thấy người dùng.");
        }

        return new UserProfileResult((int)HttpStatusCode.OK, Profile: ToProfile(user));
    }

    public async Task<UserProfileResult> UpdateProfileAsync(
        Guid userId,
        UpdateUserProfileRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) ||
            string.IsNullOrWhiteSpace(request.Email))
        {
            return new UserProfileResult(
                (int)HttpStatusCode.BadRequest,
                "Vui lòng nhập họ tên và email.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
        {
            return new UserProfileResult(
                (int)HttpStatusCode.BadRequest,
                "Email không hợp lệ.");
        }

        var address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        if (address is { Length: > 255 })
        {
            return new UserProfileResult(
                (int)HttpStatusCode.BadRequest,
                "Địa chỉ tối đa 255 ký tự.");
        }

        DateTime? birthDate = null;
        if (!string.IsNullOrWhiteSpace(request.BirthDate))
        {
            if (!DateTime.TryParseExact(request.BirthDate.Trim(), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ||
                parsed.Date > DateTime.Today ||
                parsed.Year < 1900)
            {
                return new UserProfileResult(
                    (int)HttpStatusCode.BadRequest,
                    "Ngày sinh không hợp lệ.");
            }

            birthDate = parsed.Date;
        }

        var user = await _repository.FindByIdAsync(userId);
        if (user is null)
        {
            return new UserProfileResult((int)HttpStatusCode.NotFound, "Không tìm thấy người dùng.");
        }

        if (await _repository.EmailExistsForAnotherUserAsync(email, userId))
        {
            return new UserProfileResult(
                (int)HttpStatusCode.Conflict,
                "Email đã được đăng ký.");
        }

        var citizenId = request.CitizenId?.Trim();
        if (!string.IsNullOrEmpty(citizenId))
        {
            if (user.Role != UserRoles.Customer || !CitizenIdProtection.IsValid(citizenId))
                return new UserProfileResult((int)HttpStatusCode.BadRequest, "CCCD phải gồm đúng 12 chữ số và chỉ áp dụng cho hồ sơ khách hàng.");
            user.ProtectedCitizenId = CitizenIdProtection.Protect(_identityProtection, citizenId);
        }

        user.FullName = request.FullName.Trim();
        user.Email = email;
        user.Phone = request.Phone?.Trim() ?? "";
        user.DateOfBirth = birthDate;
        user.Address = address;
        await _repository.SaveChangesAsync();

        return new UserProfileResult((int)HttpStatusCode.OK, Profile: ToProfile(user));
    }

    public async Task<UserProfileResult> ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CurrentPassword) ||
            string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return new UserProfileResult(
                (int)HttpStatusCode.BadRequest,
                "Vui lòng nhập mật khẩu hiện tại và mật khẩu mới.");
        }

        if (request.NewPassword.Length < 8)
        {
            return new UserProfileResult(
                (int)HttpStatusCode.BadRequest,
                "Mật khẩu mới phải có ít nhất 8 ký tự.");
        }

        var user = await _repository.FindByIdAsync(userId);
        if (user is null)
        {
            return new UserProfileResult((int)HttpStatusCode.NotFound, "Không tìm thấy người dùng.");
        }

        if (user.Role == UserRoles.Staff)
            return new UserProfileResult((int)HttpStatusCode.Forbidden, "Nhân viên không được tự đổi mật khẩu.");

        var verification = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.CurrentPassword);
        if (verification == PasswordVerificationResult.Failed)
        {
            return new UserProfileResult(
                (int)HttpStatusCode.BadRequest,
                "Mật khẩu hiện tại không đúng.");
        }

        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
        await _repository.SaveChangesAsync();

        return new UserProfileResult(
            (int)HttpStatusCode.OK,
            "Đổi mật khẩu thành công.");
    }

    public async Task<UserProfileResult> GetAllAsync(string? role, string? keyword)
    {
        var users = await _repository.FindAllAsync(role, keyword);
        return new UserProfileResult(
            (int)HttpStatusCode.OK,
            Profiles: users.Select(ToProfile).ToList());
    }

    private static UserProfileResponse ToProfile(User user)
    {
        return new UserProfileResponse(
            user.Id,
            user.FullName,
            user.Email,
            user.Phone,
            user.Role,
            user.DateOfBirth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            user.Address,
            user.ProtectedCitizenId is not null);
    }
}
