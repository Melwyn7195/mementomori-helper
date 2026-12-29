import path from "path"
import tailwindcss from "@tailwindcss/vite"
import react from "@vitejs/plugin-react"
import { defineConfig } from "vite"

// https://vite.dev/config/
export default defineConfig({
  // 相对资源路径, 配合 nginx 注入的 <base href="/端口/"> 支持动态反代前缀
  base: "./",
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: {
      "@": path.resolve(__dirname, "./src"),
    },
  },
  build: {
    rollupOptions: {
      output: {
        manualChunks(id) {
          const normalizedId = id.replace(/\\/g, "/")
          if (/\/node_modules\/(react|react-dom|react-router|react-router-dom|scheduler)\//.test(normalizedId)) {
            return "vendor-react"
          }
          if (/\/node_modules\/(@radix-ui|radix-ui|@floating-ui|class-variance-authority|clsx|tailwind-merge)\//.test(normalizedId)) {
            return "vendor-radix"
          }
          if (/\/node_modules\/lucide-react\//.test(normalizedId)) {
            return "vendor-icons"
          }
          if (/\/node_modules\/(@microsoft\/signalr|axios|dexie|zustand|dayjs)\//.test(normalizedId)) {
            return "vendor-data"
          }
          if (/\/src\/locales\//.test(normalizedId)) {
            return "locales"
          }
        },
      },
    },
  },
})