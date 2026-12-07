import {defineConfig} from '@playwright/test';
export default defineConfig({
 testDir:'./tests',workers:1,retries:0,timeout:30000,outputDir:'../artifacts/browser',
 use:{headless:true,viewport:{width:1280,height:900},trace:'retain-on-failure',screenshot:'only-on-failure',launchOptions:process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH?{executablePath:process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH}:{}},
 webServer:[
  {command:'dotnet run --project ../src/Shop.Legacy --no-launch-profile --urls http://127.0.0.1:5080',url:'http://127.0.0.1:5080/health/live',reuseExistingServer:!process.env.CI,env:{ASPNETCORE_ENVIRONMENT:'Development',DemoAuth:'true',MemoryStore:'true',Drafts__Mode:'Local'}},
  {command:'npm run dev:customer',url:'http://127.0.0.1:3001/',reuseExistingServer:!process.env.CI},
  {command:'npm run dev:staff',url:'http://127.0.0.1:3002/staff/',reuseExistingServer:!process.env.CI}
 ]
});
