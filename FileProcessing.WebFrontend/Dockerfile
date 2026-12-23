FROM nginx:alpine

# Thay cấu hình server mặc định của Nginx
COPY nginx.conf /etc/nginx/conf.d/default.conf

# Sao chép mã nguồn giao diện tĩnh
COPY index.html /usr/share/nginx/html/index.html
COPY app.js /usr/share/nginx/html/app.js

EXPOSE 80

CMD ["nginx", "-g", "daemon off;"]
