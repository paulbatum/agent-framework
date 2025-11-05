// Copyright (c) Microsoft. All rights reserved.

using AgentWebChat.AppHost;
using Azure.Provisioning.Storage;

var builder = DistributedApplication.CreateBuilder(args);
builder.AddAzureContainerAppEnvironment("webchat-env");

var azOpenAiResource = builder.AddParameterFromConfiguration("AzureOpenAIName", "AzureOpenAI:Name");
var azOpenAiResourceGroup = builder.AddParameterFromConfiguration("AzureOpenAIResourceGroup", "AzureOpenAI:ResourceGroup");
var chatModel = builder.AddAIModel("chat-model").AsAzureOpenAI("gpt-4o", o => o.AsExisting(azOpenAiResource, azOpenAiResourceGroup));

// Configure Azure Storage - use emulator in development, real storage in production
var storage = builder.ExecutionContext.IsPublishMode
    ? builder.AddAzureStorage("storage").ConfigureInfrastructure(infrastructure =>
    {
        foreach (var account in infrastructure.GetProvisionableResources().OfType<StorageAccount>())
        {
            account.AllowBlobPublicAccess = false;
        }

        foreach (var container in infrastructure.GetProvisionableResources().OfType<BlobContainer>())
        {
            container.PublicAccess = StoragePublicAccessType.None;
        }
    })
    : builder.AddAzureStorage("storage").RunAsEmulator(emulator => emulator.WithDataBindMount());

var grainState = storage.AddBlobs("state");
var reminders = storage.AddTables("reminders");

var orleans = builder.AddOrleans("orleans-silo")
    .WithGrainStorage("Default", grainState)
    .WithReminders(reminders);

if (builder.ExecutionContext.IsPublishMode)
{
    // Use Azure Table Storage clustering for production
    var clusteringTable = storage.AddTables("clustering");
    orleans.WithClustering(clusteringTable);
}
else
{
    // Use development clustering for local development
    orleans.WithDevelopmentClustering();
}

// Gateway sits in front of agent host.
var gateway = builder.AddProject<Projects.AgentGateway>("gateway")
    .WithExternalHttpEndpoints()
    .WithReference(orleans)
    .WithReference(chatModel);

var agentHost = builder.AddProject<Projects.AgentWebChat_AgentHost>("agenthost")
    .WithEnvironment("Worker__GatewayBaseAddress", gateway.GetEndpoint("https")!)
    .WithReference(chatModel);

// Web front-end depends on gateway (not agent host directly anymore)
builder.AddProject<Projects.AgentWebChat_Web>("webfrontend")
    .WithExternalHttpEndpoints()
    .WithReference(gateway)
    .WaitFor(gateway);

builder.Build().Run();
