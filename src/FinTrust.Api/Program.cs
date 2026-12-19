using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.IdentityModel.Tokens.Jwt;
using Amazon;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.S3;
using Amazon.S3.Model;
using FinTrust.Api;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// ======================================================
// CONFIGURATION
// ======================================================

var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("JWT key is missing.");

if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException(
        "JWT key must contain at least 32 bytes.");
}

// ======================================================
// DATABASE AND SERVICES
// ======================================================

builder.Services.AddDbContext<AppDb>(options =>
    options.UseSqlite(
        builder.Configuration.GetConnectionString("Default")));

builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();

builder.Services.AddSingleton<DocumentStore>();

builder.Services.AddScoped<AiAssistant>();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowAnyOrigin();
    });
});

// ======================================================
// JWT AUTHENTICATION
// ======================================================

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters =
            new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,

                ValidIssuer = builder.Configuration["Jwt:Issuer"],
                ValidAudience = builder.Configuration["Jwt:Audience"],

                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(jwtKey)),

                ClockSkew = TimeSpan.FromMinutes(1)
            };
    });

builder.Services.AddAuthorization();

// ======================================================
// BUILD APPLICATION
// ======================================================

var app = builder.Build();

app.UseCors();

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

// ======================================================
// DATABASE INITIALIZATION AND SEED DATA
// ======================================================

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    await db.Database.EnsureCreatedAsync();

    // Seed banking products
    if (!await db.Products.AnyAsync())
    {
        db.Products.AddRange(
            new Product
            {
                Name = "Smart Savings Account",
                Category = "Account",
                Description = "Everyday digital savings with simple onboarding.",
                Rate = "Up to 3.5% p.a.",
                Docs = "PAN, Address proof"
            },
            new Product
            {
                Name = "Flexi Personal Loan",
                Category = "Loan",
                Description = "A flexible personal loan application for planned expenses.",
                Rate = "Subject to review",
                Docs = "PAN, Address proof, Income proof"
            },
            new Product
            {
                Name = "Everyday Credit Card",
                Category = "Card",
                Description = "A digital card application with transparent tracking.",
                Rate = "Terms subject to review",
                Docs = "PAN, Address proof, Income proof"
            }
        );
    }

    // Seed demo support agent
    if (!await db.Users.AnyAsync(x => x.Email == "agent@fintrust.demo"))
    {
        var hasher = scope.ServiceProvider
            .GetRequiredService<IPasswordHasher<User>>();

        var user = new User
        {
            FullName = "Demo Support Agent",
            Email = "agent@fintrust.demo",
            Role = "Agent"
        };

        user.PasswordHash = hasher.HashPassword(user, "Demo@12345");

        db.Users.Add(user);
    }

    await db.SaveChangesAsync();
}

// ======================================================
// JWT TOKEN GENERATION
// ======================================================

string Token(User user)
{
    var claims = new[]
    {
        new Claim(
            ClaimTypes.NameIdentifier,
            user.Id.ToString()),

        new Claim(
            ClaimTypes.Name,
            user.FullName),

        new Claim(
            ClaimTypes.Email,
            user.Email),

        new Claim(
            ClaimTypes.Role,
            user.Role)
    };

    var credentials = new SigningCredentials(
        new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(jwtKey)),
        SecurityAlgorithms.HmacSha256);

    var token = new JwtSecurityToken(
        builder.Configuration["Jwt:Issuer"],
        builder.Configuration["Jwt:Audience"],
        claims,
        DateTime.UtcNow,
        DateTime.UtcNow.AddHours(4),
        credentials);

    return new JwtSecurityTokenHandler().WriteToken(token);
}

// ======================================================
// GET CURRENT USER ID
// ======================================================

int Uid(ClaimsPrincipal principal)
{
    return int.Parse(
        principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
}

// ======================================================
// AUTHENTICATION - REGISTER
// ======================================================

app.MapPost("/api/auth/register", async (
    RegisterDto r,
    AppDb db,
    IPasswordHasher<User> hasher) =>
{
    if (string.IsNullOrWhiteSpace(r.FullName) ||
        string.IsNullOrWhiteSpace(r.Email) ||
        string.IsNullOrWhiteSpace(r.Password) ||
        r.Password.Length < 10)
    {
        return Results.BadRequest(new
        {
            message = "Name, email and password (10+ characters) are required."
        });
    }

    var email = r.Email.Trim().ToLowerInvariant();

    if (await db.Users.AnyAsync(x => x.Email == email))
    {
        return Results.Conflict(new
        {
            message = "Email already registered."
        });
    }

    var user = new User
    {
        FullName = r.FullName.Trim(),
        Email = email,
        Phone = r.Phone
    };

    user.PasswordHash = hasher.HashPassword(
        user,
        r.Password);

    db.Users.Add(user);

    await db.SaveChangesAsync();

    return Results.Ok(new
    {
        token = Token(user),

        user = new
        {
            user.Id,
            user.FullName,
            user.Email,
            user.Role
        }
    });
});

// ======================================================
// AUTHENTICATION - LOGIN
// ======================================================

app.MapPost("/api/auth/login", async (
    LoginDto r,
    AppDb db,
    IPasswordHasher<User> hasher) =>
{
    if (string.IsNullOrWhiteSpace(r.Email) ||
        string.IsNullOrWhiteSpace(r.Password))
    {
        return Results.BadRequest(new
        {
            message = "Email and password are required."
        });
    }

    var email = r.Email.Trim().ToLowerInvariant();

    var user = await db.Users.SingleOrDefaultAsync(
        x => x.Email == email);

    if (user == null ||
        hasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            r.Password) == PasswordVerificationResult.Failed)
    {
        return Results.Unauthorized();
    }

    return Results.Ok(new
    {
        token = Token(user),

        user = new
        {
            user.Id,
            user.FullName,
            user.Email,
            user.Role
        }
    });
});

// ======================================================
// PRODUCTS
// ======================================================

app.MapGet("/api/products", async (AppDb db) =>
{
    return Results.Ok(
        await db.Products
            .AsNoTracking()
            .ToListAsync());
});

// ======================================================
// CUSTOMER PROFILE
// ======================================================

app.MapGet("/api/profile", async (
    ClaimsPrincipal principal,
    AppDb db) =>
{
    var user = await db.Users.FindAsync(Uid(principal));

    if (user == null)
        return Results.NotFound();

    return Results.Ok(new
    {
        user.Id,
        user.FullName,
        user.Email,
        user.Phone,
        user.Role
    });
})
.RequireAuthorization();

// ======================================================
// APPLICATIONS LIST (FIXED: documents are queried directly
// so they always appear for both customer and agent)
// ======================================================

app.MapGet("/api/applications", async (
    ClaimsPrincipal principal,
    AppDb db) =>
{
    var currentUserId = Uid(principal);
    var isAgent = principal.IsInRole("Agent");

    var query = db.Applications
        .AsNoTracking()
        .AsQueryable();

    if (!isAgent)
    {
        query = query.Where(x => x.UserId == currentUserId);
    }

    var applications = await query
        .OrderByDescending(x => x.CreatedAt)
        .Select(x => new
        {
            x.Id,
            x.UserId,

            Product = x.Product!.Name,

            x.Status,
            x.CreatedAt,
            x.Notes,

            Documents = db.Documents
                .Where(d => d.ApplicationId == x.Id)
                .OrderByDescending(d => d.UploadedAt)
                .Select(d => new
                {
                    d.Id,
                    d.FileName,
                    d.DocumentType,
                    d.UploadedAt,
                    DownloadUrl = "/api/documents/" + d.Id + "/download"
                })
                .ToList()
        })
        .ToListAsync();

    return Results.Ok(applications);
})
.RequireAuthorization();

// ======================================================
// CREATE BANKING APPLICATION
// ======================================================

app.MapPost("/api/applications", async (
    CreateAppDto r,
    ClaimsPrincipal principal,
    AppDb db) =>
{
    var product = await db.Products.FindAsync(r.ProductId);

    if (product == null)
    {
        return Results.BadRequest(new
        {
            message = "Invalid product."
        });
    }

    var userId = Uid(principal);

    var application = new BankingApplication
    {
        UserId = userId,
        ProductId = r.ProductId,
        Notes = r.Notes
    };

    db.Applications.Add(application);

    db.Notifications.Add(new Notification
    {
        UserId = userId,
        Message = $"Your {product.Name} application was submitted.",
        Type = "Application"
    });

    await db.SaveChangesAsync();

    return Results.Ok(new
    {
        application.Id,
        application.Status
    });
})
.RequireAuthorization();

// ======================================================
// KYC DOCUMENT UPLOAD (FIXED: documentType accepted from
// query string OR form body; file stored first, then DB)
// ======================================================

app.MapPost("/api/applications/{id:int}/documents", async (
    int id,
    HttpRequest request,
    ClaimsPrincipal principal,
    AppDb db,
    DocumentStore store) =>
{
    if (!request.HasFormContentType)
    {
        return Results.BadRequest(new
        {
            message = "Send the file as multipart/form-data."
        });
    }

    var form = await request.ReadFormAsync();

    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();

    var documentType =
        request.Query["documentType"].FirstOrDefault()
        ?? form["documentType"].FirstOrDefault();

    if (file == null || file.Length == 0)
    {
        return Results.BadRequest(new
        {
            message = "Please select a document."
        });
    }

    if (file.Length > 5 * 1024 * 1024)
    {
        return Results.BadRequest(new
        {
            message = "File size must not exceed 5 MB."
        });
    }

    if (string.IsNullOrWhiteSpace(documentType))
    {
        return Results.BadRequest(new
        {
            message = "Document type is required."
        });
    }

    var extension = Path.GetExtension(file.FileName).ToLowerInvariant();

    var allowedExtensions = new[]
    {
        ".pdf", ".png", ".jpg", ".jpeg"
    };

    if (!allowedExtensions.Contains(extension))
    {
        return Results.BadRequest(new
        {
            message = "Only PDF, PNG and JPG files are allowed."
        });
    }

    var application = await db.Applications
        .FirstOrDefaultAsync(x => x.Id == id);

    if (application == null ||
        (!principal.IsInRole("Agent") &&
         application.UserId != Uid(principal)))
    {
        return Results.NotFound(new
        {
            message = "Application not found."
        });
    }

    var storageKey = $"kyc/{id}/{Guid.NewGuid():N}{extension}";

    // 1. Store the file first. If this throws, nothing is saved to the DB.
    await using (var stream = file.OpenReadStream())
    {
        await store.Save(
            storageKey,
            stream,
            file.ContentType);
    }

    // 2. Save the document record and update the status together.
    var document = new KycDocument
    {
        ApplicationId = id,
        FileName = Path.GetFileName(file.FileName),
        DocumentType = documentType.Trim(),
        StorageKey = storageKey,
        UploadedAt = DateTime.UtcNow
    };

    db.Documents.Add(document);

    application.Status = "Under Review";

    await db.SaveChangesAsync();

    return Results.Ok(new
    {
        message = "KYC document uploaded successfully.",
        documentId = document.Id,
        applicationId = application.Id,
        fileName = document.FileName,
        documentType = document.DocumentType,
        uploadedAt = document.UploadedAt,
        status = application.Status
    });
})
.RequireAuthorization()
.DisableAntiforgery();

// ======================================================
// LIST DOCUMENTS OF ONE APPLICATION (NEW)
// ======================================================

app.MapGet("/api/applications/{id:int}/documents", async (
    int id,
    ClaimsPrincipal principal,
    AppDb db) =>
{
    var application = await db.Applications
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == id);

    if (application == null ||
        (!principal.IsInRole("Agent") &&
         application.UserId != Uid(principal)))
    {
        return Results.NotFound();
    }

    var docs = await db.Documents
        .AsNoTracking()
        .Where(d => d.ApplicationId == id)
        .OrderByDescending(d => d.UploadedAt)
        .Select(d => new
        {
            d.Id,
            d.FileName,
            d.DocumentType,
            d.UploadedAt,
            DownloadUrl = "/api/documents/" + d.Id + "/download"
        })
        .ToListAsync();

    return Results.Ok(docs);
})
.RequireAuthorization();

// ======================================================
// DOCUMENT VIEW / DOWNLOAD (NEW)
// Lets the agent (or the owning customer) open an uploaded
// KYC document. Requires the updated DocumentStore.cs.
// ======================================================

app.MapGet("/api/documents/{id:int}/download", async (
    int id,
    ClaimsPrincipal principal,
    AppDb db,
    DocumentStore store) =>
{
    var doc = await db.Documents
        .AsNoTracking()
        .FirstOrDefaultAsync(d => d.Id == id);

    if (doc == null)
        return Results.NotFound();

    var application = await db.Applications
        .AsNoTracking()
        .FirstOrDefaultAsync(a => a.Id == doc.ApplicationId);

    if (application == null ||
        (!principal.IsInRole("Agent") &&
         application.UserId != Uid(principal)))
    {
        return Results.NotFound();
    }

    try
    {
        var (stream, contentType) = await store.Open(doc.StorageKey);
        return Results.Stream(stream, contentType);
    }
    catch
    {
        return Results.NotFound(new
        {
            message = "File not found in storage."
        });
    }
})
.RequireAuthorization();

// ======================================================
// NOTIFICATIONS
// ======================================================

app.MapGet("/api/notifications", async (
    ClaimsPrincipal principal,
    AppDb db) =>
{
    var currentUserId = Uid(principal);

    var notifications = await db.Notifications
        .AsNoTracking()
        .Where(x => x.UserId == currentUserId)
        .OrderByDescending(x => x.CreatedAt)
        .ToListAsync();

    return Results.Ok(notifications);
})
.RequireAuthorization();

// ======================================================
// SUPPORT TICKETS
// ======================================================

app.MapGet("/api/tickets", async (
    ClaimsPrincipal principal,
    AppDb db) =>
{
    if (!principal.IsInRole("Agent"))
        return Results.Forbid();

    // Seed demo tickets
    if (!await db.Tickets.AnyAsync())
    {
        db.Tickets.AddRange(
            new Ticket
            {
                CustomerName = "Aarav Mehta",
                Subject = "KYC upload not reflecting",
                Message = "I uploaded my address proof yesterday, but my application still says documents pending. Please help."
            },
            new Ticket
            {
                CustomerName = "Mira Shah",
                Subject = "Urgent application delay",
                Message = "I have called twice and nobody has updated my loan application. This is very frustrating and I need an answer today."
            },
            new Ticket
            {
                CustomerName = "Dev Nair",
                Subject = "Thank you for the update",
                Message = "Thanks for resolving my account application. The status is clear now."
            }
        );

        await db.SaveChangesAsync();
    }

    return Results.Ok(
        await db.Tickets
            .AsNoTracking()
            .ToListAsync());
})
.RequireAuthorization();

// ======================================================
// AI TICKET SENTIMENT ANALYSIS
// ======================================================

app.MapPost("/api/tickets/{id:int}/assist", async (
    int id,
    ClaimsPrincipal principal,
    AppDb db,
    AiAssistant ai) =>
{
    if (!principal.IsInRole("Agent"))
        return Results.Forbid();

    var ticket = await db.Tickets.FindAsync(id);

    if (ticket == null)
        return Results.NotFound();

    var result = await ai.Analyze(ticket);

    ticket.Sentiment = result.Sentiment;

    await db.SaveChangesAsync();

    return Results.Ok(result);
})
.RequireAuthorization();

// ======================================================
// SUPPORT TICKET REPLY
// ======================================================

app.MapPost("/api/tickets/{id:int}/reply", async (
    int id,
    ReplyDto r,
    ClaimsPrincipal principal,
    AppDb db) =>
{
    if (!principal.IsInRole("Agent"))
        return Results.Forbid();

    if (string.IsNullOrWhiteSpace(r.Message))
    {
        return Results.BadRequest(new
        {
            message = "Reply message is required."
        });
    }

    var ticket = await db.Tickets.FindAsync(id);

    if (ticket == null)
        return Results.NotFound();

    ticket.AgentReply = r.Message.Trim();

    ticket.Status = "Responded";

    await db.SaveChangesAsync();

    return Results.Ok(new
    {
        message = "Reply saved."
    });
})
.RequireAuthorization();

// ======================================================
// APPLICATION STATUS UPDATE
// ======================================================

app.MapPatch("/api/applications/{id:int}/status", async (
    int id,
    StatusDto r,
    ClaimsPrincipal principal,
    AppDb db) =>
{
    if (!principal.IsInRole("Agent"))
        return Results.Forbid();

    var application = await db.Applications
        .Include(x => x.Product)
        .FirstOrDefaultAsync(x => x.Id == id);

    if (application == null)
        return Results.NotFound();

    var validStatuses = new[]
    {
        "Under Review",
        "Approved",
        "Rejected",
        "More Information Required"
    };

    if (!validStatuses.Contains(r.Status))
    {
        return Results.BadRequest(new
        {
            message = "Invalid application status."
        });
    }

    application.Status = r.Status;

    db.Notifications.Add(new Notification
    {
        UserId = application.UserId,

        Type = "Status",

        Message =
            $"Your {application.Product!.Name} application is now: {r.Status}."
    });

    await db.SaveChangesAsync();

    return Results.Ok(new
    {
        application.Id,
        application.Status
    });
})
.RequireAuthorization();

// ======================================================
// KYC DEBUG ENDPOINT
// AGENT ACCESS ONLY
// ======================================================

app.MapGet("/api/debug/kyc", async (
    ClaimsPrincipal principal,
    AppDb db) =>
{
    if (!principal.IsInRole("Agent"))
        return Results.Forbid();

    var documents = await db.Documents
        .AsNoTracking()
        .Select(d => new
        {
            d.Id,
            d.ApplicationId,
            d.FileName,
            d.DocumentType,
            d.UploadedAt
        })
        .ToListAsync();

    return Results.Ok(new
    {
        TotalDocuments = documents.Count,

        Application1Documents = documents
            .Where(d => d.ApplicationId == 1)
            .ToList(),

        Documents = documents
    });
})
.RequireAuthorization();

// ======================================================
// HEALTH CHECK
// ======================================================

app.MapGet("/api/health", () =>
{
    return Results.Ok(new
    {
        status = "healthy",
        utc = DateTime.UtcNow
    });
});

// ======================================================
// RUN APPLICATION
// ======================================================

app.Run(); 