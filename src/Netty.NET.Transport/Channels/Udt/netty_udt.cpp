// C ABI for the C++ UDT 4 socket and selector APIs.
#include <udt/udt.h>
#include <netinet/in.h>

namespace {
int result(int value) {
    if (value != UDT::ERROR) {
        return value;
    }
    const int code = UDT::getlasterror_code();
    return code == CUDTException::EASYNCRCV || code == CUDTException::EASYNCSND ? -1 : -code;
}

template<class T>
bool option(int fd, UDTOpt name, const T& value) {
    return UDT::setsockopt(fd, 0, name, &value, sizeof(value)) != UDT::ERROR;
}
}

extern "C" {
int netty_udt_startup() {
    return UDT::startup();
}

int netty_udt_open(int message, int rendezvous) {
    const int fd = UDT::socket(AF_INET, message ? SOCK_DGRAM : SOCK_STREAM, 0);
    if (fd == UDT::INVALID_SOCK) {
        return result(fd);
    }

    const linger disabled = {0, 0};
    const int mb = 1024 * 1024;
    if (!option(fd, UDT_SNDSYN, false) || !option(fd, UDT_RCVSYN, false) ||
        !option(fd, UDT_RENDEZVOUS, rendezvous != 0) || !option(fd, UDT_REUSEADDR, true) ||
        !option(fd, UDT_LINGER, disabled) || !option(fd, UDT_RCVBUF, 10 * mb) ||
        !option(fd, UDT_SNDBUF, 10 * mb) || !option(fd, UDP_RCVBUF, mb) || !option(fd, UDP_SNDBUF, mb)) {
        const int error = result(UDT::ERROR);
        UDT::close(fd);
        return error;
    }
    return fd;
}

void netty_udt_close(int fd) {
    UDT::close(fd);
}

int netty_udt_bind(int fd, const sockaddr_in* address) {
    return result(UDT::bind(fd, reinterpret_cast<const sockaddr*>(address), sizeof(*address)));
}

int netty_udt_connect(int fd, const sockaddr_in* address) {
    return result(UDT::connect(fd, reinterpret_cast<const sockaddr*>(address), sizeof(*address)));
}

int netty_udt_address(int fd, int peer, sockaddr_in* address) {
    int len = sizeof(*address);
    auto addr = reinterpret_cast<sockaddr*>(address);
    return result(peer ? UDT::getpeername(fd, addr, &len) : UDT::getsockname(fd, addr, &len));
}

int netty_udt_listen(int fd, int backlog) {
    return result(UDT::listen(fd, backlog));
}

int netty_udt_accept(int fd) {
    sockaddr_in peer{};
    int len = sizeof(peer);
    return result(UDT::accept(fd, reinterpret_cast<sockaddr*>(&peer), &len));
}

int netty_udt_active(int fd) {
    auto status = UDT::getsockstate(fd);
    return status == CONNECTED || status == LISTENING;
}

int netty_udt_broken(int fd) {
    return UDT::getsockstate(fd) >= BROKEN;
}

int netty_udt_send(int fd, int message, const char* bytes, int size) {
    return result(message ? UDT::sendmsg(fd, bytes, size) : UDT::send(fd, bytes, size, 0));
}

int netty_udt_recv(int fd, int message, char* bytes, int size) {
    return result(message ? UDT::recvmsg(fd, bytes, size) : UDT::recv(fd, bytes, size, 0));
}

int netty_udt_poller() {
    return result(UDT::epoll_create());
}

void netty_udt_release(int poller) {
    UDT::epoll_release(poller);
}

int netty_udt_interest(int poller, int fd, int ops) {
    if (ops == 0) {
        return result(UDT::epoll_remove_usock(poller, fd));
    }
    int events = UDT_EPOLL_ERR;
    if (ops & 1) {
        events |= UDT_EPOLL_IN;
    }
    if (ops & 2) {
        events |= UDT_EPOLL_OUT;
    }
    return result(UDT::epoll_add_usock(poller, fd, &events));
}

int netty_udt_wait(int poller, int* read, int* readers, int* write, int* writers, int millis) {
    int ready = UDT::epoll_wait2(poller, read, readers, write, writers, millis);
    if (ready == UDT::ERROR && UDT::getlasterror_code() == CUDTException::ETIMEOUT) {
        return 0;
    }
    return result(ready);
}
}
