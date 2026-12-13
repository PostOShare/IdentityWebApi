using EntityORM.DatabaseEntity;
using IdentityWebApi.Repositories;
using IdentityWebApiCommon.HelperUtility;
using IdentityWebApiCommon.Models;
using IdentityWebApiCommon.Models.DTO.Request;
using IdentityWebApiCommon.Models.DTO.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

namespace IdentityWebApi.Services
{
    public class IdentityService : IIdentityService
    {
        private readonly IdentityPMContext _context;
        private readonly IEmailRepository _mailService;
        private readonly ILogger<IdentityService> _logger;
        private readonly IConfigurationRoot _configuration;
        private readonly IDistributedCache _distributedCache;

        public IdentityService(IdentityPMContext context, IEmailRepository mailService, ILogger<IdentityService> logger,
                               IConfigurationRoot configuration, IDistributedCache distributedCache)
        {
            _context = context;
            _mailService = mailService;
            _logger = logger;
            _configuration = configuration;
            _distributedCache = distributedCache;
        }

        public async Task<BaseResponseDTO> Login(LoginRequestDTO loginRequestDTO)
        {
            _logger.LogInformation("Route: {method}, User: {username} | Checking whether user exists",
                                   Constants.LoginIdentityRoute, loginRequestDTO.Username);

            // Check whether a user exists

            Login? current = null;

            try
            {
                current = await _context.Logins.Where(user => user.Username.Equals(loginRequestDTO.Username))
                                               .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (current == null)
            {
                _logger.LogInformation("Route: {method}, User: {username} | Invalid username and/or password",
                                 Constants.LoginIdentityRoute, loginRequestDTO.Username);

                return new BaseResponseDTO
                {
                    Result = false,
                    ErrorCode = ErrorCodes.UserValidationError,
                    ErrorDescription = ErrorDescriptions.UserValidationError
                };
            }

            var exists = false;

            using (var deriveBytes = new Rfc2898DeriveBytes(loginRequestDTO.Password, Convert.FromBase64String(current.Salt)))
            {
                byte[] newKey = deriveBytes.GetBytes(20);
                exists = newKey.SequenceEqual(Convert.FromBase64String(current.Key));
            }

            if (!exists)
            {
                _logger.LogInformation("Route: {method}, User: {username} | Invalid username and/or password",
                                 Constants.LoginIdentityRoute, loginRequestDTO.Username);
                return new BaseResponseDTO
                {
                    Result = false,
                    ErrorCode = ErrorCodes.UserValidationError,
                    ErrorDescription = ErrorDescriptions.UserValidationError
                };
            }

            // If the user exists, update loginRequestDTO time
            current.LastLoginTime = DateTime.Now;

            try
            {
                _logger.LogInformation("Route: {method}, User: {username} | Updating date and time for current loginRequestDTO: {logintime}",
                                       Constants.LoginIdentityRoute, loginRequestDTO.Username, current.LastLoginTime);

                _context.Logins.Update(current);
                _context.SaveChanges();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogCritical("Route: {method}, User: {username} | An internal error occurred: {exception}",
                                 Constants.LoginIdentityRoute, loginRequestDTO.Username, ex.Message);
                throw;
            }

            //Generate a refresh token and save in DB

            _logger.LogInformation("Route: {method}, User: {username} | Generate a refresh token and save in DB",
                                   Constants.LoginIdentityRoute, loginRequestDTO.Username);

            var refresh = new TokenGenerationHelper().GenerateRefreshToken();

            _logger.LogInformation("Route: {method}, User: {username} | Checking whether loginRequestDTO exists",
                                   Constants.LoginIdentityRoute, loginRequestDTO.Username);

            UserAuth? authUser = null;

            try
            {
                authUser = await _context.UserAuths.Where(user => user.Username.Equals(loginRequestDTO.Username))
                                                   .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (authUser == null)
            {
                _logger.LogInformation("Route: {method}, User: {username} | New loginRequestDTO", Constants.LoginIdentityRoute,
                                       loginRequestDTO.Username);

                var userAuth = new UserAuth
                {
                    Username = current.Username,
                    RefreshToken = refresh,
                    CreatedTime = DateTime.Now,
                    Enabled = true
                };

                try
                {
                    _logger.LogInformation("Route: {method}, User: {username} | Adding new loginRequestDTO",
                                           Constants.LoginIdentityRoute, loginRequestDTO.Username);

                    _context.Add(userAuth);
                    _context.SaveChanges();
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogCritical("Route: {method}, User: {username} | An internal error occurred: {exception}",
                                     Constants.LoginIdentityRoute, loginRequestDTO.Username, ex.Message);
                    throw;
                }
            }
            else
            {
                _logger.LogInformation("Route: {method}, User: {username} | Login exists",
                                       Constants.LoginIdentityRoute, loginRequestDTO.Username);

                authUser.RefreshToken = refresh;
                authUser.CreatedTime = DateTime.Now;

                try
                {
                    _logger.LogInformation("Route: {method}, User: {username} | Updating loginRequestDTO",
                                           Constants.LoginIdentityRoute, loginRequestDTO.Username);

                    _context.UserAuths.Update(authUser);
                    _context.SaveChanges();
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogCritical("Route: {method}, User: {username} | An internal error occurred: {exception}",
                                     Constants.LoginIdentityRoute, loginRequestDTO.Username, ex.Message);
                    throw;
                }

            }

            return new BaseResponseDTO
            {
                Result = true,
                ErrorCode = ErrorCodes.Success,
                ErrorDescription = ErrorDescriptions.Success
            };
        }

        public async Task<BaseResponseDTO> Register(RegisterRequestDTO registerRequestDTO)
        {
            _logger.LogInformation("Route: {method}, User: {username} | Checking whether user exists",
                                   Constants.RegisterIdentityRoute, registerRequestDTO.Username);

            Login? current = null;

            try
            {
                current = await _context.Logins.Where(user => user.Username.Equals(registerRequestDTO.Username))
                                               .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (current != null)
            {
                _logger.LogInformation("Route: {method}, User: {username} | User exists",
                                       Constants.RegisterIdentityRoute, registerRequestDTO.Username);

                return new BaseResponseDTO { ErrorCode = ErrorCodes.UserExistsError, ErrorDescription = ErrorDescriptions.UserExistsError, Result = false };
            }

            //If the user does not exist, add the user with the given data to Login

            _logger.LogInformation("Route: {method}, User: {username} |  Add the user to Login",
                                   Constants.RegisterIdentityRoute, registerRequestDTO.Username);

            using (var deriveBytes = new Rfc2898DeriveBytes(registerRequestDTO.Password, 20))
            {
                var login = new Login
                {
                    Username = registerRequestDTO.Username,
                    Salt = Convert.ToBase64String(deriveBytes.Salt),
                    Key = Convert.ToBase64String(deriveBytes.GetBytes(20)),
                    RegisteredDate = DateTime.Now,
                    LastLoginTime = DateTime.Now,
                    UserRole = registerRequestDTO.UserRole,
                    IsActive = true
                };

                try
                {
                    _context.Add(login);
                    _context.SaveChanges();
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogCritical("Route: {method}, User: {username} | An internal error occurred: {exception}",
                                        Constants.RegisterIdentityRoute, registerRequestDTO.Username, ex.Message);
                    throw;
                }
            }

            _logger.LogInformation("Route: {method}, User: {username} |  Add the user to User",
                                   Constants.RegisterIdentityRoute, registerRequestDTO.Username);

            var user = new User
            {
                Username = registerRequestDTO.Username,
                Title = registerRequestDTO.Title,
                FirstName = registerRequestDTO.FirstName,
                LastName = registerRequestDTO.LastName,
                Suffix = registerRequestDTO.Suffix,
                EmailAddress = registerRequestDTO.EmailAddress,
                Phone = registerRequestDTO.Phone
            };

            try
            {
                _context.Add(user);
                _context.SaveChanges();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogCritical("Route: {method}, User: {username} | An internal error occurred: {exception}",
                                    Constants.RegisterIdentityRoute, registerRequestDTO.Username, ex.Message);
                throw;
            }

            _logger.LogInformation("Route: {method}, User: {username} |  User has been registered",
                                   Constants.RegisterIdentityRoute, registerRequestDTO.Username);

            _logger.LogInformation("Route: {method}, User: {username} | Generating refresh token",
                                  Constants.RegisterIdentityRoute, registerRequestDTO.Username);

            var userAuth = new UserAuth
            {
                Username = registerRequestDTO.Username,
                RefreshToken = new TokenGenerationHelper().GenerateRefreshToken(),
                CreatedTime = DateTime.Now,
                LastUpdatedTime = DateTime.Now,
                Enabled = true
            };

            try
            {
                _context.Add(userAuth);
                _context.SaveChanges();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogCritical("Route: {method}, User: {username} | An internal error occurred: {exception}",
                                    Constants.RegisterIdentityRoute, registerRequestDTO.Username, ex.Message);
                throw;
            }

            _logger.LogInformation("Route: {method}, User: {username} | Refresh token generated",
                                  Constants.RegisterIdentityRoute, registerRequestDTO.Username);

            return new BaseResponseDTO { ErrorCode = ErrorCodes.Success, ErrorDescription = ErrorDescriptions.Success, Result = true };
        }

        public async Task<BaseResponseDTO> UserData(UserDataRequestDTO userDataRequestDTO)
        {
            _logger.LogInformation("Route: {method}, User: {username} | Checking whether the user exists",
                                   Constants.SearchIdentityRoute, userDataRequestDTO.Username);

            // Check whether a user with the username exists
            try
            {
                var user = await _context.Users.Where(user => user.Username.Equals(userDataRequestDTO.Username) && user.EmailAddress.Equals(userDataRequestDTO.EmailAddress))
                                                .FirstOrDefaultAsync();

                if (user == null)
                {
                    _logger.LogError("Route: {method}, User: {username} | Invalid username and/or email",
                                     Constants.SearchIdentityRoute, userDataRequestDTO.Username);

                    return new BaseResponseDTO { ErrorCode = ErrorCodes.UserValidationError, ErrorDescription = ErrorDescriptions.UserValidationError, Result = false };
                }
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            _logger.LogInformation("Route: {method}, User: {username} |  User exists",
                                  Constants.SearchIdentityRoute, userDataRequestDTO.Username);

            return new BaseResponseDTO { ErrorCode = ErrorCodes.Success, ErrorDescription = ErrorDescriptions.Success, Result = true };
        }

        public async Task<BaseResponseDTO> SendVerification(UpdateRequestDTO updateRequestDTO)
        {
            _logger.LogInformation("Route: {method}, User: {username} | Checking whether the user exists",
                                   Constants.VerifyIdentityRoute, updateRequestDTO.Username);

            User? user = null;
            try
            {
                user = await _context.Users.Where(user => user.Username.Equals(updateRequestDTO.Username))
                                                  .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (user == null)
            {
                _logger.LogInformation("Route: {method}, User: {username} | Invalid username",
                                 Constants.VerifyIdentityRoute, updateRequestDTO.Username);
                return new BaseResponseDTO { ErrorCode = ErrorCodes.UserValidationError, ErrorDescription = ErrorDescriptions.UserValidationError, Result = false };
            }

            var otpModel = new OTPModel();
            var otp = otpModel.CreateOTP();

            var otpvalidate = new Otpvalidate
            {
                Username = updateRequestDTO.Username,
                Otp = otp,
                RequestedTime = DateTime.UtcNow,
                RetryAttempt = 0
            };

            try
            {
                _context.Otpvalidates.Add(otpvalidate);
                _context.SaveChanges();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            var body = otpModel.Body(otp);

            _logger.LogInformation("Route: {method}, User: {username} | Sending OTP to email",
                                   Constants.VerifyIdentityRoute, updateRequestDTO.Username);

            var sent = await _mailService.SendMail(user.EmailAddress, Constants.Subject, body);

            if (sent)
            {
                _logger.LogInformation("Route: {method}, User: {username} | OTP was sent",
                                       Constants.VerifyIdentityRoute, updateRequestDTO.Username);
                return new BaseResponseDTO { ErrorCode = ErrorCodes.Success, ErrorDescription = ErrorDescriptions.Success, Result = true };
            }
            else
            {
                _logger.LogInformation("Route: {method}, User: {username} | A server error occurred",
                                       Constants.VerifyIdentityRoute, updateRequestDTO.Username);
                throw new Exception("An internal error occurred while sending OTP");
            }
        }

        public async Task<BaseResponseDTO> ValidatePasscode(ValidatePasscodeRequestDTO validatePasscodeRequestDTO)
        {
            _logger.LogInformation("Route: {method}, User: {username} | Checking whether the user exists",
                                   Constants.ValidatePasscodeIdentityRoute, validatePasscodeRequestDTO.Username);

            Otpvalidate? exist = null;
            try
            {
                exist = await _context.Otpvalidates.Where(user => user.Username.Equals(validatePasscodeRequestDTO.Username))
                                                   .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (exist == null)
            {
                _logger.LogInformation("Route: {method}, User: {username} | Invalid username",
                                 Constants.ValidatePasscodeIdentityRoute, validatePasscodeRequestDTO.Username);

                return new BaseResponseDTO { ErrorCode = ErrorCodes.UserValidationError, ErrorDescription = ErrorDescriptions.UserValidationError, Result = false };
            }

            if (exist.Otp == validatePasscodeRequestDTO.Otp)
            {
                _logger.LogInformation("Route: {method}, User: {username} | OTP entered is valid",
                                       Constants.ValidatePasscodeIdentityRoute, validatePasscodeRequestDTO.Username);

                return new BaseResponseDTO { ErrorCode = ErrorCodes.Success, ErrorDescription = ErrorDescriptions.Success, Result = true };
            }
            else
            {
                _logger.LogInformation("Route: {method}, User: {username} | OTP entered is invalid",
                                       Constants.ValidatePasscodeIdentityRoute, validatePasscodeRequestDTO.Username);

                if (exist.RetryAttempt < 4)
                {
                    _logger.LogInformation("Route: {method}, User: {username} | Updating the request attempt",
                                           Constants.ValidatePasscodeIdentityRoute, validatePasscodeRequestDTO.Username);

                    exist.RetryAttempt++;

                    try
                    {
                        _context.Otpvalidates.Update(exist);
                        _context.SaveChanges();
                    }
                    catch (DbUpdateException ex)
                    {
                        _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                        throw;
                    }

                    return new BaseResponseDTO { ErrorCode = ErrorCodes.InvalidOTPError, ErrorDescription = ErrorDescriptions.InvalidOTPError, Result = false };
                }
                else
                {
                    _logger.LogInformation("Route: {method}, User: {username} | Maximum attempts have been attempted",
                                           Constants.ValidatePasscodeIdentityRoute, validatePasscodeRequestDTO.Username);
                    return new BaseResponseDTO { ErrorCode = ErrorCodes.OTPCountExceededError, ErrorDescription = ErrorDescriptions.OTPCountExceededError, Result = false };
                }
            }
        }

        public async Task<BaseResponseDTO> UpdateKeySalt(LoginRequestDTO updateRequestDTO)
        {
            _logger.LogInformation("Route: {method}, User: {username} | Checking whether the user exists",
                                   Constants.ChangeCredentialsIdentityRoute, updateRequestDTO.Username);

            Login? current = null;
            try
            {
                current = await _context.Logins.Where(user => user.Username.Equals(updateRequestDTO.Username))
                                               .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (current == null)
            {
                _logger.LogInformation("Route: {method}, User: {username} | Invalid username",
                                 Constants.ChangeCredentialsIdentityRoute, updateRequestDTO.Username);

                return new BaseResponseDTO { ErrorCode = ErrorCodes.UserValidationError, ErrorDescription = ErrorDescriptions.UserValidationError, Result = false };
            }

            _logger.LogInformation("Route: {method}, User: {username} | Updating Key and Salt",
                                   Constants.ChangeCredentialsIdentityRoute, updateRequestDTO.Username);

            using (var deriveBytes = new Rfc2898DeriveBytes(updateRequestDTO.Password, 20))
            {
                current.Salt = Convert.ToBase64String(deriveBytes.Salt);
                current.Key = Convert.ToBase64String(deriveBytes.GetBytes(20));

                try
                {
                    _context.Update(current);
                    _context.SaveChanges();
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                    throw;
                }
            }

            _logger.LogInformation("Route: {method}, User: {username} | Key and Salt were updated",
                                   Constants.ChangeCredentialsIdentityRoute, updateRequestDTO.Username);

            return new BaseResponseDTO { ErrorCode = ErrorCodes.Success, ErrorDescription = ErrorDescriptions.Success, Result = true };
        }

        public async Task<AuthResultDTO> GenerateAccessToken(CreateTokenRequestDTO createTokenRequestDTO)
        {
            _logger.LogInformation("Route: {method}, Username: {username} | Checking whether the authentication data exists",
                                   Constants.GenerateAccessTokenIdentityRoute, createTokenRequestDTO.CurrentUserId);

            UserAuth? authUser = null;
            try
            {
                authUser = await _context.UserAuths.Where(user => user.Username.Equals(createTokenRequestDTO.CurrentUserId))
                                                   .FirstOrDefaultAsync();
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            if (authUser == null || string.IsNullOrEmpty(authUser.RefreshToken))
            {
                _logger.LogInformation("Route: {method}, Username: {username} | Invalid username",
                                 Constants.GenerateAccessTokenIdentityRoute, createTokenRequestDTO.CurrentUserId);

                return new AuthResultDTO
                {
                    AccessToken = string.Empty,
                    Result = false,
                    ErrorCode = ErrorCodes.UsernameTokenError,
                    ErrorDescription = ErrorDescriptions.UsernameTokenError
                };
            }

            var refresh = authUser.RefreshToken;

            // if the refresh token's created time is more than 1 day it is expired
            if (DateTime.Compare(authUser.CreatedTime.AddDays(1), DateTime.UtcNow) < 0)
            {
                _logger.LogInformation("Route: {method} | Generating refresh token", Constants.GenerateAccessTokenIdentityRoute);

                try
                {
                    refresh = new TokenGenerationHelper().GenerateRefreshToken();
                    authUser.CreatedTime = DateTime.Now;
                    authUser.LastUpdatedTime = DateTime.Now;
                    authUser.RefreshToken = refresh;
                }
                catch (Exception ex)
                {
                    _logger.LogCritical("Exception while creating refresh token {exception}", ex.Message);
                    throw;
                }

                try
                {
                    _context.UserAuths.Update(authUser);
                    _context.SaveChanges();
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                    throw;
                }
            }

            // Attempt obtaining token from the Redis cache

            string? access = string.Empty;
            try
            {
                access = await _distributedCache.GetStringAsync(createTokenRequestDTO.CurrentUserId);
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while caching access token {exception}", ex.Message);
                throw;
            }

            if (!string.IsNullOrEmpty(access))
            {
                _logger.LogInformation("Route: {method}, Refresh token: {token} | Access token retrieved from Redis cache",
                                       Constants.GenerateAccessTokenIdentityRoute, access);

                return new AuthResultDTO
                {
                    AccessToken = access,
                    Result = true,
                    ErrorCode = ErrorCodes.Success,
                    ErrorDescription = ErrorDescriptions.Success
                };
            }

            _logger.LogInformation("Route: {method}, Refresh token: {token} | Generating access token",
                                  Constants.GenerateAccessTokenIdentityRoute, refresh);
            try
            {
                access = new TokenGenerationHelper().GenerateAccessToken(createTokenRequestDTO.CurrentUserId, _configuration["Jwt:Issuer"]!, _configuration["Jwt:SigningKey"]!);
                authUser.AccessToken = access;
                authUser.LastUpdatedTime = DateTime.Now;
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while creating access token {exception}", ex.Message);
                throw;
            }

            try
            {
                _context.UserAuths.Update(authUser);
                _context.SaveChanges();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                throw;
            }

            _logger.LogInformation("Route: {method}, Refresh token: {token}, Access token: {accessToken} | Token(s) were created",
                                  Constants.GenerateAccessTokenIdentityRoute, refresh, access);

            var options = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(Convert.ToDouble(_configuration["DistributedCacheSettings:CacheDuration"]))
            };

            try
            {
                await _distributedCache.SetStringAsync(createTokenRequestDTO.CurrentUserId, access, options);
                _logger.LogInformation("Route: {method}, Refresh token: {token}, Access token: {accessToken} | Token(s) were created",
                                  Constants.GenerateAccessTokenIdentityRoute, refresh, access);
            }
            catch (Exception ex)
            {
                _logger.LogCritical("Exception while caching access token {exception}", ex.Message);
                throw;
            }

            return new AuthResultDTO
            {
                AccessToken = access,
                Result = true,
                ErrorCode = ErrorCodes.Success,
                ErrorDescription = ErrorDescriptions.Success
            };
        }

        public async Task<AuthResultDTO> ValidateAccessToken(ValidateTokenRequestDTO validateTokenRequestDTO)
        {
            _logger.LogInformation("Route: {method}, Access token: {token} | Validating the refresh token",
                                   Constants.ValidateAccessTokenIdentityRoute, validateTokenRequestDTO.AccessToken);

            try
            {
                // Attempt obtaining token from the Redis cache
                string? token = await _distributedCache.GetStringAsync(validateTokenRequestDTO.CurrentUserId);

                if (!string.IsNullOrEmpty(token))
                {
                    if (token.Equals(validateTokenRequestDTO.AccessToken))
                    {
                        _logger.LogInformation("Route: {method}, Access token: {token}, Username: {username} | Access token for user is valid",
                                         Constants.GenerateAccessTokenIdentityRoute, validateTokenRequestDTO.AccessToken, validateTokenRequestDTO.CurrentUserId);
                        return new AuthResultDTO
                        {
                            AccessToken = validateTokenRequestDTO.AccessToken,
                            Result = true,
                            ErrorCode = ErrorCodes.Success,
                            ErrorDescription = ErrorDescriptions.Success
                        };
                    }
                    else
                    {
                        _logger.LogInformation("Route: {method}, Access token: {token}, Username: {username} | Invalid access token",
                                         Constants.GenerateAccessTokenIdentityRoute, validateTokenRequestDTO.AccessToken, validateTokenRequestDTO.CurrentUserId);
                        return new AuthResultDTO
                        {
                            AccessToken = validateTokenRequestDTO.AccessToken,
                            Result = false,
                            ErrorCode = ErrorCodes.InvalidAccessTokenError,
                            ErrorDescription = ErrorDescriptions.InvalidAccessTokenError
                        };
                    }
                }

                UserAuth? authUser = null;
                try
                {
                    authUser = await _context.UserAuths.Where(user => user.Username.Equals(validateTokenRequestDTO.CurrentUserId) && user.AccessToken!.Equals(validateTokenRequestDTO.AccessToken))
                                                       .FirstOrDefaultAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogCritical("Exception while querying SQL database {exception}", ex.Message);
                    throw;
                }

                if (authUser == null || string.IsNullOrEmpty(authUser.RefreshToken) || DateTime.Compare(authUser.CreatedTime.AddDays(1), DateTime.Now) < 0)
                {
                    _logger.LogInformation("Route: {method}, Access token: {token}, Username: {username} | Invalid refresh token",
                                     Constants.GenerateAccessTokenIdentityRoute, validateTokenRequestDTO.AccessToken, validateTokenRequestDTO.CurrentUserId);

                    return new AuthResultDTO
                    {
                        AccessToken = validateTokenRequestDTO.AccessToken,
                        Result = false,
                        ErrorCode = ErrorCodes.UsernameTokenError,
                        ErrorDescription = ErrorDescriptions.UsernameTokenError
                    };
                }
                else if (DateTime.Compare(authUser.LastUpdatedTime.AddHours(1), DateTime.Now) < 0)
                {
                    _logger.LogInformation("Route: {method}, Access token: {token}, Username: {username} | Access token has expired",
                                     Constants.GenerateAccessTokenIdentityRoute, validateTokenRequestDTO.AccessToken, validateTokenRequestDTO.CurrentUserId);
                    return new AuthResultDTO
                    {
                        AccessToken = validateTokenRequestDTO.AccessToken,
                        Result = false,
                        ErrorCode = ErrorCodes.InvalidAccessTokenError,
                        ErrorDescription = ErrorDescriptions.InvalidAccessTokenError
                    };
                }
                else
                {
                    _logger.LogInformation("Route: {method}, Access token: {token}, Username: {username} | Access token for user is valid",
                                     Constants.GenerateAccessTokenIdentityRoute, validateTokenRequestDTO.AccessToken, validateTokenRequestDTO.CurrentUserId);

                    var options = new DistributedCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(Convert.ToDouble(_configuration["DistributedCacheSettings:CacheDuration"]))
                    };

                    await _distributedCache.SetStringAsync(validateTokenRequestDTO.CurrentUserId, authUser.AccessToken, options);

                    return new AuthResultDTO
                    {
                        AccessToken = validateTokenRequestDTO.AccessToken,
                        Result = true,
                        ErrorCode = ErrorCodes.Success,
                        ErrorDescription = ErrorDescriptions.Success
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogCritical("The token is invalid or unknown exception: {exception}", ex.Message);

                return new AuthResultDTO
                {
                    ErrorCode = ErrorCodes.InvalidAccessTokenError,
                    ErrorDescription = ErrorDescriptions.InvalidAccessTokenError,
                    Result = false
                };
            }
        }
    }
}