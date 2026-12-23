# Windows
dotnet publish BRMM_EXPER.csproj -c Release -r win-x64 --self-contained true -o .\dist\win-x64
# Linux
dotnet restore BRMM_EXPER.csproj -r linux-x64
dotnet msbuild BRMM_EXPER.csproj /t:CreateDeb /p:Configuration=Release /p:RuntimeIdentifier=linux-x64 /p:SelfContained=true