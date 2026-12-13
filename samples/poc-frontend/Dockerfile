# Use official Node.js image for building
FROM node:20 AS build
WORKDIR /app
ARG REACT_APP_BFF_URL=https://localhost:3000/gateway
ENV REACT_APP_BFF_URL=${REACT_APP_BFF_URL}
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
RUN npm run build

# Use official Nginx image for serving static files
FROM nginx:alpine AS production
WORKDIR /usr/share/nginx/html
COPY --from=build /app/build .
COPY nginx.conf /etc/nginx/nginx.conf
COPY localhost.crt /etc/nginx/certs/localhost.crt
COPY localhost.key /etc/nginx/certs/localhost.key
EXPOSE 80 3000
