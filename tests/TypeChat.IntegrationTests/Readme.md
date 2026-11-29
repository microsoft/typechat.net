# Running Tests
The integration tests **require an Azure or OpenAI key** and will just skip if one is not available. 

## API Keys for Tests

- Create appSettings.Development.json in this folder and override the ApiKey property defined in [appSettings.json](./appSettings.json)
- In Visual Studio, set File properties to Copy Always
- Build

### About API Keys
Read about API Keys in the [Project README](../../README.md)

## Multimodal (image) and Responses API tests

`TestMultimodalEndToEnd` covers image input and the OpenAI Responses API:

- `DescribeMicrosoftLogo_FromFile` sends the bundled `microsoft-logo.png` with its caption request in
  a separate message. It validates the strongly typed result on both Chat Completions and Responses.
  The deployment must support vision on both routes; the test selects the Azure API version for each.
- `TranslateSentiment_ResponsesApi` exercises the `/responses` route. The api-version is set to a
  Responses-capable value automatically; the configured resource/deployment must support the
  Responses API. 