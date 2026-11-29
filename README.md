SAIGONBITE – SOFTWARE ENGINEERING FINAL PROJECT

1. GitHub Repository

GitHub Repository:
https://github.com/huynhngochien6210/SaigonBite.git

Release Tag:
[v1.0.0]

2. Deployed Application

Web Application:
https://saigonbite-t2zf.onrender.com/Home/Portal

The application is deployed and can be accessed through the web browser using the link above.

3. Database Setup

Database Management System:
Microsoft SQL Server

Database Name:
SaigonBiteDb

The application uses Entity Framework Core with SQL Server.

To set up the database locally:

Step 1: Install Microsoft SQL Server 2022 and SQL Server Management Studio (SSMS).

Step 2: Create a database named:

SaigonBiteDb

Step 3: Configure the connection string in `appsettings.json`:

"ConnectionStrings": {
    "DefaultConnection": "YOUR_CONNECTION_STRING"
}

Step 4: Open the project in Visual Studio and restore NuGet packages.

Step 5: Apply Entity Framework Core migrations using Package Manager Console:

Update-Database

Alternatively, use:

dotnet ef database update

Step 6: Run the application:

dotnet run

The application will connect to the configured SQL Server database and create/update the required tables through Entity Framework Core migrations.

4. Notes

- Do not commit database passwords or other sensitive credentials to GitHub.
- The deployed application uses the production database configuration provided for the project.
- The project is developed using ASP.NET Core MVC, .NET 8, Entity Framework Core, and Microsoft SQL Server.
