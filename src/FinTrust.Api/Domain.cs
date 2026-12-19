using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.EntityFrameworkCore;

namespace FinTrust.Api;
public class AppDb(DbContextOptions<AppDb> o) : DbContext(o)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<BankingApplication> Applications => Set<BankingApplication>();
    public DbSet<KycDocument> Documents => Set<KycDocument>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Ticket> Tickets => Set<Ticket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Explicitly map the collection to KycDocument.ApplicationId.
        // This prevents EF from creating/using a second shadow FK column
        // named BankingApplicationId, which caused uploaded documents to
        // appear disconnected from their application.
        modelBuilder.Entity<BankingApplication>()
            .HasMany(application => application.Documents)
            .WithOne()
            .HasForeignKey(document => document.ApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<KycDocument>()
            .HasIndex(document => document.ApplicationId);
    }
}
public class User{public int Id{get;set;}public string FullName{get;set;}="";public string Email{get;set;}="";public string PasswordHash{get;set;}="";public string Role{get;set;}="Customer";public string? Phone{get;set;}}
public class Product{public int Id{get;set;}public string Name{get;set;}="";public string Category{get;set;}="";public string Description{get;set;}="";public string Rate{get;set;}="";public string Docs{get;set;}="";}
public class BankingApplication{public int Id{get;set;}public int UserId{get;set;}public int ProductId{get;set;}public Product? Product{get;set;}public string Status{get;set;}="Submitted";public string? Notes{get;set;}public DateTime CreatedAt{get;set;}=DateTime.UtcNow;public List<KycDocument> Documents{get;set;}=[];}
public class KycDocument{public int Id{get;set;}public int ApplicationId{get;set;}public string FileName{get;set;}="";public string DocumentType{get;set;}="Other";public string StorageKey{get;set;}="";public DateTime UploadedAt{get;set;}=DateTime.UtcNow;}
public class Notification{public int Id{get;set;}public int UserId{get;set;}public string Type{get;set;}="Info";public string Message{get;set;}="";public DateTime CreatedAt{get;set;}=DateTime.UtcNow;}
public class Ticket{public int Id{get;set;}public string CustomerName{get;set;}="";public string Subject{get;set;}="";public string Message{get;set;}="";public string Sentiment{get;set;}="Neutral";public string Status{get;set;}="Open";public string? AgentReply{get;set;}}
public record RegisterDto(string FullName,string Email,string Password,string? Phone);public record LoginDto(string Email,string Password);public record CreateAppDto(int ProductId,string? Notes);public record StatusDto(string Status);public record ReplyDto(string Message);
public record ActionTip(string Action,string Reason,string Priority);public record AiOutput(string Summary,string SuggestedResponse,string Sentiment,List<ActionTip> NextBestActions,string Disclaimer);
public class AiAssistant(IConfiguration cfg){
 public async Task<AiOutput> Analyze(Ticket t){
  if(bool.TryParse(cfg["AWS:UseBedrock"],out var yes)&&yes&&!string.IsNullOrWhiteSpace(cfg["AWS:BedrockModelId"])){
   try{return await Bedrock(t);}catch{/* use deterministic fallback when model access/configuration is unavailable */}
  }
  var m=t.Message.ToLowerInvariant();var sentiment=m.Contains("frustrat")||m.Contains("urgent")||m.Contains("delay")?"Negative":m.Contains("thank")||m.Contains("great")?"Positive":"Neutral";
  var reply=sentiment=="Negative"?$"Hello {t.CustomerName}, I'm sorry for the delay and understand this is important. I will verify the latest application state and check whether any documents or reviews are pending. We will share an update through your registered channel.":$"Hello {t.CustomerName}, thank you for contacting us. I will review your concern and help with the next step. We will keep you informed.";
  var actions=new List<ActionTip>();if(m.Contains("kyc")||m.Contains("document"))actions.Add(new("Verify KYC document status","The customer mentions a document; confirm receipt, readability and matching application.", "High"));
  if(sentiment=="Negative")actions.Add(new("Prioritize human follow-up","Urgency or frustration calls for a timely agent response.","High"));
  actions.Add(new("Check application timeline","Confirm the latest workflow state and the team responsible for the next step.","Medium"));
  actions.Add(new("Send verified status update","Share only confirmed facts and the expected next update.","Medium"));
  return new($"Customer {t.CustomerName} contacted support about {t.Subject}. {t.Message}",reply,sentiment,actions,"AI assistance only. Verify facts and edit before sending. Never use this output for credit decisions.");
 }
 async Task<AiOutput> Bedrock(Ticket t){
  using var client=new AmazonBedrockRuntimeClient(RegionEndpoint.GetBySystemName(cfg["AWS:Region"]));
  var prompt=$"Analyze this banking support ticket. Do not make credit decisions or invent facts. Return JSON keys Summary, SuggestedResponse, Sentiment (Positive/Neutral/Negative), NextBestActions (array with Action, Reason, Priority). Ticket subject: {t.Subject}. Message: {t.Message}";
  var body=JsonSerializer.Serialize(new{anthropic_version="bedrock-2023-05-31",max_tokens=650,messages=new[]{new{role="user",content=new[]{new{type="text",text=prompt}}}}});
  var res=await client.InvokeModelAsync(new InvokeModelRequest{ModelId=cfg["AWS:BedrockModelId"],ContentType="application/json",Accept="application/json",Body=new MemoryStream(Encoding.UTF8.GetBytes(body))});
  using var doc=JsonDocument.Parse(res.Body);var raw=doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString()!;var start=raw.IndexOf('{');var end=raw.LastIndexOf('}');
  return JsonSerializer.Deserialize<AiOutput>(raw[start..(end+1)],new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
 }
}
