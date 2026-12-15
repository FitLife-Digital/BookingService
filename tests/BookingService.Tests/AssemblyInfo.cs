using Microsoft.VisualStudio.TestTools.UnitTesting;

// Testene køres efter hinanden, ligesom i MemberService. Integrationstestene deler én MongoDB-container.
[assembly: DoNotParallelize]
